using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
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
        Assert.False(defaultConfig.Enabled);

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
    public async Task PairingHandlers_RejectWhenStopped_IssueQrTicket_CapServerName_AndRateLimitBruteForce()
    {
        using var provider = _fx.CreateProvider();
        var startHandler = provider.GetRequiredService<StartPairingTicketHandler>();
        var exchangeHandler = provider.GetRequiredService<ExchangePairingPinHandler>();
        var host = provider.GetRequiredService<ILanSyncHostService>();

        // Reject issuing pairing ticket while host server is not running
        var stoppedRes = await startHandler.HandleAsync(new StartPairingTicketCommand("192.168.1.42", 47821));
        Assert.False(stoppedRes.IsSuccess);
        Assert.Equal("LanSync.NotRunning", stoppedRes.Error!.Code);

        var hostStart = await host.StartAsync(new LanSyncStartOptions(BindAddress: IPAddress.Loopback.ToString(), Port: 0, EnableMdns: false));
        Assert.True(hostStart.IsSuccess, hostStart.Error?.Description);
        try
        {
            var longServerName = new string('X', 80) + " Studio Desktop";
            var ticketRes = await startHandler.HandleAsync(new StartPairingTicketCommand("192.168.1.42", 47821, longServerName));
            Assert.True(ticketRes.IsSuccess, ticketRes.Error?.Description);
            var ticket = ticketRes.Value;
            Assert.Equal(6, ticket.Pin.Length);
            Assert.All(ticket.Pin, c => Assert.True(char.IsDigit(c)));
            Assert.StartsWith("meloberry://pair?v=1&", ticket.QrUri, StringComparison.Ordinal);
            Assert.Contains("host=192.168.1.42", ticket.QrUri, StringComparison.Ordinal);
            Assert.Contains("port=47821", ticket.QrUri, StringComparison.Ordinal);
            Assert.Contains($"pin={ticket.Pin}", ticket.QrUri, StringComparison.Ordinal);
            Assert.Contains($"fp={ticket.CertFingerprintSha256}", ticket.QrUri, StringComparison.Ordinal);
            Assert.True(Encoding.UTF8.GetByteCount(ticket.QrUri) <= 271, $"QR URI exceeded v10 271-byte cap: {ticket.QrUri.Length}");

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
        finally
        {
            await host.StopAsync();
        }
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

    [Fact]
    public async Task SelfSignedTlsCertificateStore_ProtectsPfxWithDpapiOnWindows_AndDeletesCngKeyOnDispose()
    {
        var certPath = Path.Combine(_fx.AppDataDir, "lan_sync", "cert.pfx");
        string? firstCngKeyName;
        string fp1;

        using (var provider1 = _fx.CreateProvider())
        {
            var store1 = (SelfSignedTlsCertificateStore)provider1.GetRequiredService<ILanSyncCertificateProvider>();
            var cert1 = await store1.GetOrCreateCertificateAsync();
            Assert.True(cert1.HasPrivateKey);
            fp1 = await store1.GetFingerprintSha256Async();
            firstCngKeyName = store1.ActiveWindowsCngKeyUniqueName;

            var storedBytes = await File.ReadAllBytesAsync(certPath);
            if (OperatingSystem.IsWindows())
            {
                Assert.True(storedBytes.AsSpan().StartsWith(SelfSignedTlsCertificateStore.DpapiMagicHeader));
                Assert.False(string.IsNullOrWhiteSpace(firstCngKeyName));
                Assert.True(CngKey.Exists(firstCngKeyName!, CngProvider.MicrosoftSoftwareKeyStorageProvider));
            }
        }

        if (OperatingSystem.IsWindows() && !string.IsNullOrWhiteSpace(firstCngKeyName))
        {
            Assert.False(CngKey.Exists(firstCngKeyName, CngProvider.MicrosoftSoftwareKeyStorageProvider));
        }

        // Reloading from DPAPI-protected file preserves fingerprint
        using (var provider2 = _fx.CreateProvider())
        {
            var store2 = provider2.GetRequiredService<ILanSyncCertificateProvider>();
            Assert.Equal(fp1, await store2.GetFingerprintSha256Async());
        }

        // Plaintext / corrupt cert.pfx without DPAPI header is cleanly regenerated on Windows
        if (OperatingSystem.IsWindows())
        {
            await File.WriteAllBytesAsync(certPath, Encoding.UTF8.GetBytes("not-a-dpapi-protected-pfx"));
            using var provider3 = _fx.CreateProvider();
            var store3 = provider3.GetRequiredService<ILanSyncCertificateProvider>();
            var fp3 = await store3.GetFingerprintSha256Async();
            Assert.Equal(64, fp3.Length);
            Assert.NotEqual(fp1, fp3);
            var regeneratedBytes = await File.ReadAllBytesAsync(certPath);
            Assert.True(regeneratedBytes.AsSpan().StartsWith(SelfSignedTlsCertificateStore.DpapiMagicHeader));
        }
    }

    [Fact]
    public async Task LanSyncOrchestrator_ComputesAssetAwareContentHash_AndEvictsStaleAndOrphanedCacheEntries()
    {
        using var provider = _fx.CreateProvider();
        var apply = provider.GetRequiredService<ApplySpecHandler>();
        var wsRepo = provider.GetRequiredService<IWorkspaceRepository>();
        var orchestrator = provider.GetRequiredService<ILanSyncOrchestrator>();

        var srcDir = _fx.SubDir("src_ws_assets");
        var specJsonPath = Path.Combine(srcDir, "session.json");
        await File.WriteAllTextAsync(specJsonPath, """
            {
              "schemaVersion": "0.0",
              "title": "Anatomy Atlas",
              "subject": "Medicine",
              "topic": "Anatomy",
              "components": [
                {
                  "id": "comp_notes",
                  "kind": "article",
                  "title": "Notes",
                  "specs": [
                    {
                      "id": "b_text",
                      "topic": "text",
                      "data": { "text": "See figure." }
                    }
                  ]
                }
              ]
            }
            """);

        var applyRes = await apply.HandleAsync(new ApplySpecCommand(specJsonPath, WorkingDirectory: _fx.SubDir("ws_assets")));
        Assert.True(applyRes.IsSuccess, applyRes.Error?.Description);
        var sessionId = applyRes.Value.TargetId;
        var found = (await wsRepo.FindSessionAsync(sessionId))!;

        var assetsDir = Path.Combine(found.StorageDirectory, "assets");
        Directory.CreateDirectory(assetsDir);
        var imgPath = Path.Combine(assetsDir, "diagram.bin");
        await File.WriteAllBytesAsync(imgPath, [1, 2, 3, 4, 5, 6, 7, 8]);

        var cat1 = await orchestrator.GetCatalogAsync();
        Assert.True(cat1.IsSuccess);
        var hash1 = cat1.Value.Sessions.Single(s => s.SessionId == sessionId).ContentHashSha256;

        var pkg1 = await orchestrator.ExportSessionPackageAsync(sessionId);
        Assert.True(pkg1.IsSuccess, pkg1.Error?.Description);
        Assert.True(File.Exists(pkg1.Value.FilePath));

        // Modify asset bytes (same length) without modifying session IR
        await File.WriteAllBytesAsync(imgPath, [9, 8, 7, 6, 5, 4, 3, 2]);

        var cat2 = await orchestrator.GetCatalogAsync();
        Assert.True(cat2.IsSuccess);
        var hash2 = cat2.Value.Sessions.Single(s => s.SessionId == sessionId).ContentHashSha256;
        Assert.NotEqual(hash1, hash2);

        var pkg2 = await orchestrator.ExportSessionPackageAsync(sessionId);
        Assert.True(pkg2.IsSuccess, pkg2.Error?.Description);
        Assert.True(File.Exists(pkg2.Value.FilePath));
        Assert.False(File.Exists(pkg1.Value.FilePath), "Stale package cache entry must be evicted after content hash changes.");

        // Plant an orphaned cache entry for a non-existent session and verify GetCatalogAsync prunes it
        var cacheDir = Path.GetDirectoryName(pkg2.Value.FilePath)!;
        var orphanPath = Path.Combine(cacheDir, $"deleted_session_{new string('a', 64)}.mbypkg");
        await File.WriteAllBytesAsync(orphanPath, [0x50, 0x4B, 0x05, 0x06]);
        Assert.True(File.Exists(orphanPath));

        var cat3 = await orchestrator.GetCatalogAsync();
        Assert.True(cat3.IsSuccess);
        Assert.False(File.Exists(orphanPath), "Orphaned package cache entry must be pruned on catalog scan.");
        Assert.True(File.Exists(pkg2.Value.FilePath), "Active session cache entry must be preserved.");
    }

    [Fact]
    public async Task LanSyncTlsServer_RejectsConflictingTransferEncodingAndContentLengthWith400()
    {
        using var provider = _fx.CreateProvider();
        var host = provider.GetRequiredService<ILanSyncHostService>();
        var startRes = await host.StartAsync(new LanSyncStartOptions(BindAddress: IPAddress.Loopback.ToString(), Port: 0, EnableMdns: false));
        Assert.True(startRes.IsSuccess, startRes.Error?.Description);

        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, startRes.Value.Port);
            await using var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false, (_, _, _, _) => true);
            await ssl.AuthenticateAsClientAsync("localhost");

            var rawReq = "POST /api/lan/pair HTTP/1.1\r\n" +
                         "Host: localhost\r\n" +
                         "Transfer-Encoding: chunked\r\n" +
                         "Content-Length: 5\r\n" +
                         "\r\n" +
                         "0\r\n\r\n";
            await ssl.WriteAsync(Encoding.ASCII.GetBytes(rawReq));
            await ssl.FlushAsync();

            var buf = new byte[1024];
            int read = await ssl.ReadAsync(buf);
            var responseText = Encoding.ASCII.GetString(buf, 0, read);
            Assert.StartsWith("HTTP/1.1 400 Bad Request", responseText, StringComparison.Ordinal);
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [Fact]
    public void NetworkAddressHelper_RankCandidates_PrioritizesPhysicalGatewayOverWslAndVpn()
    {
        var candidates = new[]
        {
            new LanInterfaceCandidate(IPAddress.Parse("172.24.0.1"), "vEthernet (WSL)", "Hyper-V Virtual Ethernet Adapter", NetworkInterfaceType.Ethernet, HasDefaultGateway: false),
            new LanInterfaceCandidate(IPAddress.Parse("100.64.1.2"), "Tailscale", "Tailscale Tunnel", NetworkInterfaceType.Ethernet, HasDefaultGateway: false),
            new LanInterfaceCandidate(IPAddress.Parse("10.8.0.2"), "OpenVPN", "TAP-Windows Adapter V9", NetworkInterfaceType.Ethernet, HasDefaultGateway: true),
            new LanInterfaceCandidate(IPAddress.Parse("169.254.12.34"), "Wi-Fi", "Intel Wi-Fi 6E", NetworkInterfaceType.Wireless80211, HasDefaultGateway: false),
            new LanInterfaceCandidate(IPAddress.Parse("10.0.0.15"), "Ethernet", "Realtek PCIe GbE Family Controller", NetworkInterfaceType.Ethernet, HasDefaultGateway: true),
            new LanInterfaceCandidate(IPAddress.Parse("192.168.1.42"), "Wi-Fi", "Intel(R) Wi-Fi 6E AX211", NetworkInterfaceType.Wireless80211, HasDefaultGateway: true)
        };

        var ranked = NetworkAddressHelper.RankCandidates(candidates).Select(ip => ip.ToString()).ToList();
        Assert.Equal("192.168.1.42", ranked[0]);
        Assert.Equal("10.0.0.15", ranked[1]);
        Assert.DoesNotContain("169.254.12.34", ranked);
        Assert.True(ranked.IndexOf("192.168.1.42") < ranked.IndexOf("172.24.0.1"));
        Assert.True(ranked.IndexOf("10.0.0.15") < ranked.IndexOf("10.8.0.2"));
    }

    [Fact]
    public void MdnsServiceAdvertiser_HandlesDnsCompressionPointers_ServiceEnumeration_AndGoodbyeTtlZero()
    {
        // Build a 2-question DNS query where Q1 is "_tcp.local" and Q2 uses a compression pointer "_meloberry" -> ptr to "_tcp.local"
        using var compressedQuery = new MemoryStream();
        Span<byte> hdr = stackalloc byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(hdr[4..6], 2); // QDCOUNT = 2
        compressedQuery.Write(hdr);

        int tcpLocalOffset = (int)compressedQuery.Position; // 12
        compressedQuery.Write([4, (byte)'_', (byte)'t', (byte)'c', (byte)'p', 5, (byte)'l', (byte)'o', (byte)'c', (byte)'a', (byte)'l', 0]);
        compressedQuery.Write([0, 12, 0, 1]); // PTR IN

        // Q2: "_meloberry" + pointer to offset 12 (0xC0, 0x0C)
        compressedQuery.Write([10, (byte)'_', (byte)'m', (byte)'e', (byte)'l', (byte)'o', (byte)'b', (byte)'e', (byte)'r', (byte)'r', (byte)'y']);
        compressedQuery.Write([(byte)(0xC0 | ((tcpLocalOffset >> 8) & 0x3F)), (byte)(tcpLocalOffset & 0xFF)]);
        compressedQuery.Write([0, 12, 0, 1]); // PTR IN

        Assert.True(MdnsServiceAdvertiser.IsQueryForMeloberry(compressedQuery.ToArray()));
        Assert.Equal(MdnsQueryMatch.ServiceInstance, MdnsServiceAdvertiser.ClassifyQuery(compressedQuery.ToArray()));

        // Malicious self-looping compression pointer (0xC0 0x0C at offset 12) must not hang and must return false
        var loopPacket = new byte[18];
        BinaryPrimitives.WriteUInt16BigEndian(loopPacket.AsSpan(4, 2), 1);
        loopPacket[12] = 0xC0;
        loopPacket[13] = 0x0C;
        Assert.False(MdnsServiceAdvertiser.IsQueryForMeloberry(loopPacket));

        // Service enumeration query for _services._dns-sd._udp.local
        using var enumQuery = new MemoryStream();
        Span<byte> enumHdr = stackalloc byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(enumHdr[4..6], 1);
        enumQuery.Write(enumHdr);
        foreach (var label in MdnsServiceAdvertiser.ServiceEnumerationName.Split('.'))
        {
            var lb = Encoding.ASCII.GetBytes(label);
            enumQuery.WriteByte((byte)lb.Length);
            enumQuery.Write(lb);
        }
        enumQuery.WriteByte(0);
        enumQuery.Write([0, 12, 0, 1]);
        Assert.Equal(MdnsQueryMatch.ServiceEnumeration, MdnsServiceAdvertiser.ClassifyQuery(enumQuery.ToArray()));

        var enumResponse = MdnsServiceAdvertiser.BuildServiceEnumerationPacket(ttl: 120);
        Assert.Contains("_meloberry", Encoding.ASCII.GetString(enumResponse), StringComparison.Ordinal);

        // Goodbye packet encodes TTL = 0 in the first PTR answer record
        var goodbye = MdnsServiceAdvertiser.BuildAnnouncementPacket(
            "Studio",
            "studio",
            47821,
            "Studio",
            "0123456789abcdef",
            [IPAddress.Parse("192.168.1.42")],
            ttl: 0);
        // Header (12 bytes) + "_meloberry._tcp.local\0" (1+10+1+4+1+5+1 = 23 bytes) + TYPE(2) + CLASS(2) = offset 39 -> TTL (4 bytes)
        uint ptrTtl = BinaryPrimitives.ReadUInt32BigEndian(goodbye.AsSpan(12 + 23 + 4, 4));
        Assert.Equal(0u, ptrTtl);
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
