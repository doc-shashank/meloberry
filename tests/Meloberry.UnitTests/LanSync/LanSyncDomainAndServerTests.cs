using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Meloberry.Application.LanSync;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Analytics;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.LanSync;
using Meloberry.Infrastructure.LanSync;
using Meloberry.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.UnitTests.LanSync;

public sealed class LanSyncDomainAndServerTests : IDisposable
{
    static LanSyncDomainAndServerTests()
    {
        DomainContentSpecRegistry.RegisterQuestionKindCatalog();
    }

    private readonly WorkspaceTestFixture _fx = new("mby_lansync_tests");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public void DomainEntities_HaveNonPublicConstructorsAndNonPublicPropertySetters()
    {
        var types = new[]
        {
            typeof(PairedCompanionDevice),
            typeof(LanSyncConfiguration),
            typeof(PairingTicket)
        };

        foreach (var entity in types)
        {
            Assert.Empty(entity.GetConstructors(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance));
            foreach (var prop in entity.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            {
                if (prop.SetMethod is not null)
                    Assert.False(prop.SetMethod.IsPublic, $"Property '{entity.Name}.{prop.Name}' must not have a public setter.");
            }
        }
    }

    [Fact]
    public async Task SelfSignedTlsCertificateStore_PersistsAndReloadsIdenticalFingerprint()
    {
        using var provider1 = _fx.CreateProvider();
        var certProvider1 = provider1.GetRequiredService<ILanSyncCertificateProvider>();

        var cert1 = await certProvider1.GetOrCreateCertificateAsync();
        Assert.NotNull(cert1);
        Assert.True(cert1.HasPrivateKey);

        var fp1 = await certProvider1.GetFingerprintSha256Async();
        Assert.Equal(64, fp1.Length);
        Assert.Equal(fp1, fp1.ToLowerInvariant());

        var expectedFp = Convert.ToHexStringLower(cert1.GetCertHash(HashAlgorithmName.SHA256));
        Assert.Equal(expectedFp, fp1);

        // Reload with a fresh DI container pointing at the same AppData directory
        using var provider2 = _fx.CreateProvider();
        var certProvider2 = provider2.GetRequiredService<ILanSyncCertificateProvider>();
        var fp2 = await certProvider2.GetFingerprintSha256Async();
        Assert.Equal(fp1, fp2);
    }

    [Fact]
    public async Task DeviceStore_HashesBearerTokenAtRest_AndSupportsRevocation()
    {
        using var provider = _fx.CreateProvider();
        var store = provider.GetRequiredService<ILanSyncDeviceStore>();

        var defaultConfig = await store.GetConfigurationAsync();
        Assert.True(defaultConfig.Enabled);

        const string plaintextToken = "mby_tok_super_secret_device_token_123456";
        var paired = await store.RegisterDeviceAsync("Pixel 9 Pro", "android", plaintextToken);

        Assert.False(string.IsNullOrWhiteSpace(paired.DeviceId));
        Assert.Equal("Pixel 9 Pro", paired.DeviceName);
        Assert.False(paired.IsRevoked);

        // Ensure plaintext token is NOT stored in app_settings.db
        var dbPath = Path.Combine(_fx.AppDataDir, "app_settings.db");
        await using (var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT TokenHashSha256 FROM LanSyncDevices WHERE DeviceId = $id;";
            cmd.Parameters.AddWithValue("$id", paired.DeviceId);
            var storedHash = (string?)await cmd.ExecuteScalarAsync();
            Assert.NotNull(storedHash);
            Assert.NotEqual(plaintextToken, storedHash);
            Assert.Equal(64, storedHash!.Length);
        }

        var validated = await store.ValidateTokenAsync(plaintextToken);
        Assert.NotNull(validated);
        Assert.Equal(paired.DeviceId, validated!.DeviceId);

        var revoked = await store.RevokeDeviceAsync(paired.DeviceId);
        Assert.True(revoked);

        var afterRevoke = await store.ValidateTokenAsync(plaintextToken);
        Assert.Null(afterRevoke);
    }

    [Fact]
    public async Task PairingHandlers_IssueQrTicket_ExchangeValidPin_AndRateLimitBruteForce()
    {
        using var provider = _fx.CreateProvider();
        var startHandler = provider.GetRequiredService<StartPairingTicketHandler>();
        var exchangeHandler = provider.GetRequiredService<ExchangePairingPinHandler>();

        var ticketRes = await startHandler.HandleAsync(new StartPairingTicketCommand("192.168.1.42", 47821));
        Assert.True(ticketRes.IsSuccess, ticketRes.Error?.Description);
        var ticket = ticketRes.Value;
        Assert.Equal(6, ticket.Pin.Length);
        Assert.All(ticket.Pin, c => Assert.True(char.IsDigit(c)));
        Assert.StartsWith("meloberry://pair?v=1&", ticket.QrUri, StringComparison.Ordinal);
        Assert.Contains("host=192.168.1.42", ticket.QrUri, StringComparison.Ordinal);
        Assert.Contains("port=47821", ticket.QrUri, StringComparison.Ordinal);
        Assert.Contains($"pin={ticket.Pin}", ticket.QrUri, StringComparison.Ordinal);
        Assert.Contains($"fp={ticket.CertFingerprintSha256}", ticket.QrUri, StringComparison.Ordinal);

        // Wrong PIN fails
        var badRes = await exchangeHandler.HandleAsync(new ExchangePairingPinCommand("000000", "Bad Phone", "android"));
        Assert.False(badRes.IsSuccess);
        Assert.Equal("LanSync.InvalidPin", badRes.Error!.Code);

        // Valid PIN succeeds and consumes the ticket
        var goodRes = await exchangeHandler.HandleAsync(new ExchangePairingPinCommand(ticket.Pin, "Galaxy Tab S9", "android"));
        Assert.True(goodRes.IsSuccess, goodRes.Error?.Description);
        Assert.False(string.IsNullOrWhiteSpace(goodRes.Value.BearerToken));
        Assert.Equal("Galaxy Tab S9", goodRes.Value.Device.DeviceName);

        // Replaying the already-consumed PIN must fail
        var replayRes = await exchangeHandler.HandleAsync(new ExchangePairingPinCommand(ticket.Pin, "Replay Phone", "android"));
        Assert.False(replayRes.IsSuccess);

        // Rate limit after 5 invalid attempts on a fresh ticket
        var ticket2Res = await startHandler.HandleAsync(new StartPairingTicketCommand("192.168.1.42", 47821));
        Assert.True(ticket2Res.IsSuccess);
        for (int i = 0; i < 5; i++)
        {
            var wrongPin = ticket2Res.Value.Pin == "999999" ? "888888" : "999999";
            await exchangeHandler.HandleAsync(new ExchangePairingPinCommand(wrongPin, "Attacker", "android"));
        }

        var lockedRes = await exchangeHandler.HandleAsync(new ExchangePairingPinCommand(ticket2Res.Value.Pin, "Legit", "android"));
        Assert.False(lockedRes.IsSuccess);
        Assert.Equal("LanSync.RateLimited", lockedRes.Error!.Code);
    }

    [Fact]
    public async Task LanSyncTlsServer_EndToEnd_PairsStreamsPackagesIngestsTelemetryAndManagesExamTargets()
    {
        using var provider = _fx.CreateProvider();

        // Seed a valid study session with 1 MCQ question using canonical session.json via ApplySpecHandler
        var apply = provider.GetRequiredService<ApplySpecHandler>();
        var wsRepo = provider.GetRequiredService<IWorkspaceRepository>();
        var srcDir = _fx.SubDir("src_ws_cardio");
        var specJsonPath = Path.Combine(srcDir, "session.json");
        await File.WriteAllTextAsync(specJsonPath, """
            {
              "schemaVersion": "0.0",
              "title": "Cardiology Foundations",
              "description": "Core hemodynamics",
              "subject": "Medicine",
              "topic": "Cardiology",
              "components": [
                {
                  "id": "comp_hemo",
                  "kind": "quiz",
                  "title": "Hemodynamics Quiz",
                  "specs": [
                    {
                      "id": "q_left_ventricle",
                      "topic": "mcq",
                      "data": {
                        "text": "Which chamber pumps blood into the systemic circulation?",
                        "explanation": "The left ventricle ejects blood through the aortic valve.",
                        "options": [
                          { "text": "Right atrium", "isCorrect": false },
                          { "text": "Left ventricle", "isCorrect": true },
                          { "text": "Right ventricle", "isCorrect": false },
                          { "text": "Left atrium", "isCorrect": false }
                        ]
                      }
                    }
                  ]
                }
              ]
            }
            """);

        var applyRes = await apply.HandleAsync(new ApplySpecCommand(specJsonPath, WorkingDirectory: _fx.SubDir("ws_cardio")));
        Assert.True(applyRes.IsSuccess, applyRes.Error?.Description);
        var sessionId = applyRes.Value.TargetId;
        var loaded = (await wsRepo.FindSessionAsync(sessionId))!;
        var quizComp = loaded.Session.Components.Single(c => c.Quiz is not null);
        var q = quizComp.Quiz!.Questions[0];

        // Start TLS LAN host on loopback ephemeral port
        var host = provider.GetRequiredService<ILanSyncHostService>();
        var startRes = await host.StartAsync(new LanSyncStartOptions(BindAddress: IPAddress.Loopback.ToString(), Port: 0, EnableMdns: false));
        Assert.True(startRes.IsSuccess, startRes.Error?.Description);

        try
        {
            var status = startRes.Value;
            Assert.True(status.IsRunning);
            Assert.True(status.Port > 0);
            Assert.Equal(64, status.CertFingerprintSha256.Length);

            using var client = CreatePinnedTlsClient(status.CertFingerprintSha256, status.Port);

            // 1. Unauthenticated protected call must return 401
            using (var unauth = await client.GetAsync("/api/lan/catalog"))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);
            }

            // 2. Pair using ticket PIN
            var ticketRes = await provider.GetRequiredService<StartPairingTicketHandler>()
                .HandleAsync(new StartPairingTicketCommand("127.0.0.1", status.Port));
            Assert.True(ticketRes.IsSuccess);

            string bearerToken;
            using (var pairResp = await client.PostAsync(
                "/api/lan/pair",
                new StringContent(JsonSerializer.Serialize(new { pin = ticketRes.Value.Pin, deviceName = "Pixel 9", platform = "android" }), Encoding.UTF8, "application/json")))
            {
                Assert.Equal(HttpStatusCode.OK, pairResp.StatusCode);
                using var doc = JsonDocument.Parse(await pairResp.Content.ReadAsStringAsync());
                bearerToken = doc.RootElement.GetProperty("bearerToken").GetString()!;
                Assert.False(string.IsNullOrWhiteSpace(bearerToken));
            }

            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);

            // 3. GET /api/lan/ping
            using (var pingResp = await client.GetAsync("/api/lan/ping"))
            {
                Assert.Equal(HttpStatusCode.OK, pingResp.StatusCode);
                using var doc = JsonDocument.Parse(await pingResp.Content.ReadAsStringAsync());
                Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("serverName").GetString()));
                Assert.True(doc.RootElement.TryGetProperty("dueCount", out _));
            }

            // 4. GET /api/lan/catalog
            using (var catResp = await client.GetAsync("/api/lan/catalog"))
            {
                Assert.Equal(HttpStatusCode.OK, catResp.StatusCode);
                using var doc = JsonDocument.Parse(await catResp.Content.ReadAsStringAsync());
                var sessions = doc.RootElement.GetProperty("sessions");
                Assert.True(sessions.GetArrayLength() >= 1);
                var match = sessions.EnumerateArray().First(s => s.GetProperty("sessionId").GetString() == sessionId);
                Assert.Equal("Cardiology Foundations", match.GetProperty("name").GetString());
                Assert.Equal(1, match.GetProperty("questionCount").GetInt32());
                Assert.Equal(64, match.GetProperty("contentHashSha256").GetString()!.Length);
            }

            // 5. GET /api/lan/sessions/{id}/package -> valid .mbypkg v0 with targetPlatform == "android"
            using (var pkgResp = await client.GetAsync($"/api/lan/sessions/{Uri.EscapeDataString(sessionId)}/package"))
            {
                Assert.Equal(HttpStatusCode.OK, pkgResp.StatusCode);
                var pkgBytes = await pkgResp.Content.ReadAsByteArrayAsync();
                Assert.NotEmpty(pkgBytes);
                using var ms = new MemoryStream(pkgBytes);
                using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
                var manifestEntry = zip.GetEntry("manifest.json");
                Assert.NotNull(manifestEntry);
                using var reader = new StreamReader(manifestEntry!.Open(), Encoding.UTF8);
                using var manifestDoc = JsonDocument.Parse(await reader.ReadToEndAsync());
                Assert.Equal("0.0", manifestDoc.RootElement.GetProperty("packageVersion").GetString());
                Assert.Equal("android", manifestDoc.RootElement.GetProperty("targetPlatform").GetString());
                Assert.True(manifestDoc.RootElement.GetProperty("integrity").TryGetProperty("workspace.json", out _));
            }

            // 6. POST /api/lan/telemetry (idempotent)
            var completedAt = "2026-12-28T10:00:00Z";
            var reportPayload = new SessionAnalysisReport(
                SchemaVersion: SessionAnalysisReport.CurrentSchemaVersion,
                WorkspaceId: sessionId,
                Title: "Cardiology Foundations",
                StartedAtUtc: "2026-12-28T09:58:00Z",
                CompletedAtUtc: completedAt,
                TotalDurationMs: 12000,
                Summary: new SessionAnalysisSummary(1, 1, 0, 0, 0.0, 0, new FlashcardRatingCounts(0, 0, 0, 0), 0),
                Slides:
                [
                    new SlideAnalysisEntry(
                        SlideIndex: 0,
                        Id: q.Id,
                        Kind: "mcq",
                        ActiveTimeSpentMs: 12000,
                        VisitedCount: 1,
                        CheckAttempts: 1,
                        SelectedOptionIndices: [0],
                        CorrectOptionIndices: [1],
                        FirstTryCorrect: false,
                        IsCorrect: false,
                        RefKey: "q_left_ventricle",
                        ComponentId: quizComp.Id,
                        TopicTitle: "Hemodynamics Quiz",
                        SelectedDistractors: ["Right atrium"])
                ],
                WeakItemIds: [q.Id],
                SessionMode: SessionModes.Standard,
                SourceOrigin: "android-lan",
                Subject: "Medicine",
                Topic: "Cardiology");

            var telemetryBody = JsonSerializer.Serialize(new { reports = new[] { reportPayload } }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            using (var t1 = await client.PostAsync("/api/lan/telemetry", new StringContent(telemetryBody, Encoding.UTF8, "application/json")))
            {
                Assert.Equal(HttpStatusCode.OK, t1.StatusCode);
                using var doc = JsonDocument.Parse(await t1.Content.ReadAsStringAsync());
                var results = doc.RootElement.GetProperty("results");
                Assert.Equal(1, results.GetArrayLength());
                Assert.False(results[0].GetProperty("alreadyIngested").GetBoolean());
                Assert.Equal(1, results[0].GetProperty("cardsUpdated").GetInt32());
            }

            using (var t2 = await client.PostAsync("/api/lan/telemetry", new StringContent(telemetryBody, Encoding.UTF8, "application/json")))
            {
                Assert.Equal(HttpStatusCode.OK, t2.StatusCode);
                using var doc = JsonDocument.Parse(await t2.Content.ReadAsStringAsync());
                Assert.True(doc.RootElement.GetProperty("results")[0].GetProperty("alreadyIngested").GetBoolean());
            }

            // 7. GET /api/lan/review/dashboard
            using (var dashResp = await client.GetAsync("/api/lan/review/dashboard"))
            {
                Assert.Equal(HttpStatusCode.OK, dashResp.StatusCode);
                using var doc = JsonDocument.Parse(await dashResp.Content.ReadAsStringAsync());
                Assert.True(doc.RootElement.GetProperty("kpis").GetProperty("totalTrackedCards").GetInt32() >= 1);
            }

            // 8. POST /api/lan/review/deck (cram mode returns a valid android .mbypkg with origin metadata)
            var deckBody = JsonSerializer.Serialize(new { mode = "cram", limit = 10, workspaceId = sessionId });
            using (var deckResp = await client.PostAsync("/api/lan/review/deck", new StringContent(deckBody, Encoding.UTF8, "application/json")))
            {
                Assert.Equal(HttpStatusCode.OK, deckResp.StatusCode);
                var deckBytes = await deckResp.Content.ReadAsByteArrayAsync();
                using var ms = new MemoryStream(deckBytes);
                using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
                var wsEntry = zip.GetEntry("workspace.json");
                Assert.NotNull(wsEntry);
                using var sr = new StreamReader(wsEntry!.Open(), Encoding.UTF8);
                var wsJson = await sr.ReadToEndAsync();
                Assert.Contains(sessionId, wsJson, StringComparison.Ordinal);
                Assert.Contains(q.Id, wsJson, StringComparison.Ordinal);
            }

            // 9. PUT & DELETE /api/lan/review/exams/{workspaceId}
            var examBody = JsonSerializer.Serialize(new
            {
                examName = "USMLE Step 1",
                targetDateUtc = "2027-06-15T00:00:00Z",
                dailyCap = 50
            });
            using (var putResp = await client.PutAsync(
                $"/api/lan/review/exams/{Uri.EscapeDataString(sessionId)}",
                new StringContent(examBody, Encoding.UTF8, "application/json")))
            {
                Assert.Equal(HttpStatusCode.OK, putResp.StatusCode);
                using var doc = JsonDocument.Parse(await putResp.Content.ReadAsStringAsync());
                Assert.Equal("USMLE Step 1", doc.RootElement.GetProperty("examName").GetString());
                Assert.Equal(50, doc.RootElement.GetProperty("dailyCap").GetInt32());
            }

            using (var delResp = await client.DeleteAsync($"/api/lan/review/exams/{Uri.EscapeDataString(sessionId)}"))
            {
                Assert.Equal(HttpStatusCode.OK, delResp.StatusCode);
                using var doc = JsonDocument.Parse(await delResp.Content.ReadAsStringAsync());
                Assert.True(doc.RootElement.GetProperty("deleted").GetBoolean());
            }
        }
        finally
        {
            await host.StopAsync();
        }
    }

    private static HttpClient CreatePinnedTlsClient(string expectedFingerprintSha256, int port)
    {
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
            {
                if (cert is null) return false;
                var actualFp = Convert.ToHexStringLower(cert.GetCertHash(HashAlgorithmName.SHA256));
                return string.Equals(actualFp, expectedFingerprintSha256, StringComparison.OrdinalIgnoreCase);
            }
        };

        return new HttpClient(handler, disposeHandler: true)
        {
            BaseAddress = new Uri($"https://127.0.0.1:{port}")
        };
    }
}
