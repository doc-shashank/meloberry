using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs;

public sealed record GetSchemaQuery(
    IReadOnlyList<string>? Topics = null,
    bool IncludeIcons = false,
    bool IncludeNested = false,
    bool IncludeTemplates = false,
    bool IncludeJsonSchema = false,
    string? Subtype = null);

public sealed record SchemaModeOptionSpec(
    string Key,
    string Label,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? IconKey = null);

public sealed record SchemaModeGroupSpec(
    string FieldName,
    string Label,
    bool MultiSelect,
    IReadOnlyList<SchemaModeOptionSpec> Options);

public sealed record SchemaTopicDefinition(
    string Topic,
    string CompactSignature,
    string Command,
    string Summary,
    bool DisallowUnmappedProperties,
    IReadOnlyList<TopicFieldSpec> Fields,
    object Example,
    string Scope = "content",
    string Category = "question",
    string? DisplayName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<SchemaModeGroupSpec>? ModeGroups = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    bool? SupportsImage = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    bool? SupportsBodyFile = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? AuthoringHint = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    JsonElement? StarterData = null);

public sealed record GetSchemaResponse(
    IReadOnlyList<string> RequestedTopics,
    IReadOnlyList<SchemaTopicDefinition> Schemas,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyDictionary<string, string>? Icons = null,
    string SchemaVersion = ProtocolVersions.SessionIrSchemaVersion,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyDictionary<string, IReadOnlyList<TopicFieldSpec>>? NestedTypes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    JsonElement? SessionIrJsonSchema = null);

public sealed class GetSchemaHandler
{
    public sealed record TopicClassification(string Topic, string Scope, string Category);

    private static readonly Dictionary<string, string> CoreNonSpecDisplayNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["session"] = "Study Session",
        ["article"] = "Study Article",
        ["quiz"] = "Practice Quiz",
        ["session-ir"] = "Canonical Session IR"
    };

    private static readonly IReadOnlyList<TopicClassification> CoreTopicCatalog =
    [
        new("session", "content", "container"),
        new("article", "content", "container"),
        new("quiz", "content", "container"),
        .. ContentTopicCatalog.ArticleTopics.Select(t => new TopicClassification(t, "content", "block")),
        .. ContentTopicCatalog.QuizTopics.Select(t => new TopicClassification(t, "content", "question")),
        new("session-ir", "other", "format")
    ];

    public static readonly IReadOnlyList<string> SupportedTopics =
        CoreTopicCatalog.Select(t => t.Topic).ToArray();

    public static readonly IReadOnlyList<string> SupportedGroups =
        ["@content", "@containers", "@blocks", "@questions", "@other", "@formats", "@workflows"];

    private static readonly Dictionary<string, Func<SchemaTopicDefinition>> CoreNonSpecBuilders = new(StringComparer.Ordinal)
    {
        ["session"] = BuildSessionSchema,
        ["article"] = BuildArticleSchema,
        ["quiz"] = BuildQuizSchema,
        ["session-ir"] = BuildSessionIrSchema
    };

    private readonly ISpecIconProvider _iconProvider;
    private readonly IContentSpecRegistry _specRegistry;
    private readonly IReadOnlyList<TopicClassification> _topicCatalog;
    private readonly IReadOnlyList<string> _supportedTopics;
    private readonly Dictionary<string, ISchemaTopicContributor> _contributorsByTopic;

    public GetSchemaHandler(
        ISpecIconProvider iconProvider,
        IContentSpecRegistry specRegistry,
        IEnumerable<ISchemaTopicContributor>? topicContributors = null)
    {
        _iconProvider = iconProvider ?? throw new ArgumentNullException(nameof(iconProvider));
        _specRegistry = specRegistry ?? throw new ArgumentNullException(nameof(specRegistry));

        var catalog = new List<TopicClassification>(CoreTopicCatalog);
        var seen = new HashSet<string>(catalog.Select(t => t.Topic), StringComparer.OrdinalIgnoreCase);
        _contributorsByTopic = new Dictionary<string, ISchemaTopicContributor>(StringComparer.OrdinalIgnoreCase);

        if (topicContributors is not null)
        {
            foreach (var contributor in topicContributors)
            {
                if (contributor is null || string.IsNullOrWhiteSpace(contributor.Topic))
                    continue;
                var topicKey = contributor.Topic.Trim().ToLowerInvariant();
                _contributorsByTopic[topicKey] = contributor;
                if (seen.Add(topicKey))
                    catalog.Add(new TopicClassification(topicKey, contributor.Scope, contributor.Category));
            }
        }

        _topicCatalog = catalog;
        _supportedTopics = catalog.Select(t => t.Topic).ToArray();
    }

    public IReadOnlyList<string> GetSupportedTopics() => _supportedTopics;

    public Task<Result<GetSchemaResponse>> HandleAsync(GetSchemaQuery query, CancellationToken cancellationToken = default)
    {
        if (query.Topics is { Count: > 0 } && query.Topics.Any(string.IsNullOrWhiteSpace))
        {
            return Task.FromResult(Result<GetSchemaResponse>.Failure(new Error(
                "Schema.InvalidTopic",
                "Spec topic name cannot be empty or whitespace.",
                ErrorType.Validation)));
        }

        if (query.Subtype is not null && string.IsNullOrWhiteSpace(query.Subtype))
        {
            return Task.FromResult(Result<GetSchemaResponse>.Failure(new Error(
                "Schema.InvalidSubtype",
                "Option '--subtype' cannot be empty or whitespace.",
                ErrorType.Validation)));
        }

        var rawTokens = (query.Topics ?? [])
            .Select(t => t.Trim().ToLowerInvariant())
            .ToList();

        var requested = new List<string>();
        foreach (var token in rawTokens)
        {
            if (token.StartsWith('@'))
            {
                var expanded = ExpandGroupToken(token);
                if (expanded is null)
                {
                    return Task.FromResult(Result<GetSchemaResponse>.Failure(new Error(
                        "Schema.TopicNotFound",
                        $"Unknown spec group '{token}'. Supported groups: {string.Join(", ", SupportedGroups)}. Supported topics: {string.Join(", ", _supportedTopics)}.",
                        ErrorType.NotFound)));
                }
                foreach (var topic in expanded)
                {
                    if (!requested.Contains(topic, StringComparer.Ordinal))
                        requested.Add(topic);
                }
                continue;
            }

            if (!_supportedTopics.Contains(token, StringComparer.Ordinal))
            {
                return Task.FromResult(Result<GetSchemaResponse>.Failure(new Error(
                    "Schema.TopicNotFound",
                    $"Unknown spec topic '{token}'. Supported topics: {string.Join(", ", _supportedTopics)}. Supported groups: {string.Join(", ", SupportedGroups)}.",
                    ErrorType.NotFound)));
            }

            if (!requested.Contains(token, StringComparer.Ordinal))
                requested.Add(token);
        }

        var activeTopics = requested.Count == 0 ? _supportedTopics.ToList() : requested;

        if (!string.IsNullOrWhiteSpace(query.Subtype))
        {
            var subtypeTokens = query.Subtype
                .Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var allowedSubtypeKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in activeTopics)
            {
                if (_specRegistry.TryGetByTopic(t, out var specMod))
                {
                    foreach (var grp in specMod.ModeGroups)
                    {
                        foreach (var opt in grp.Options)
                            allowedSubtypeKeys.Add(opt.Key);
                    }
                }
            }

            foreach (var tok in subtypeTokens)
            {
                if (!allowedSubtypeKeys.Contains(tok))
                {
                    var allowedDesc = allowedSubtypeKeys.Count > 0
                        ? $"Allowed: {string.Join(", ", allowedSubtypeKeys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))}."
                        : "The requested topic(s) do not define mode/subtype variants.";
                    return Task.FromResult(Result<GetSchemaResponse>.Failure(new Error(
                        "Schema.UnknownSubtype",
                        $"Unknown subtype token '{tok}' for topic(s) [{string.Join(", ", activeTopics)}]. {allowedDesc}",
                        ErrorType.Validation)));
                }
            }
        }

        var schemas = new List<SchemaTopicDefinition>();

        foreach (var t in activeTopics)
        {
            if (_specRegistry.TryGetByTopic(t, out var module))
            {
                var def = module.BuildSchemaDefinition();
                JsonElement? starterData = null;
                if (query.IncludeTemplates)
                {
                    bool dummyPh = false;
                    var starterNode = ContentSpecStarterFactory.BuildPlaceholderData(t, query.Subtype, $"{t}_1", ref dummyPh);
                    starterData = WorkspaceIrProjector.ToJsonElement(starterNode);
                }

                def = def with
                {
                    DisplayName = def.DisplayName ?? module.DisplayName,
                    ModeGroups = module.ModeGroups,
                    SupportsImage = module.SupportsImage,
                    SupportsBodyFile = ContentTopicCatalog.SupportsBodyFile(t),
                    AuthoringHint = query.IncludeTemplates ? module.AuthoringHint : null,
                    StarterData = starterData
                };
                schemas.Add(def);
            }
            else if (CoreNonSpecBuilders.TryGetValue(t, out var coreBuilder))
            {
                var def = coreBuilder();
                def = def with { DisplayName = def.DisplayName ?? CoreNonSpecDisplayNames.GetValueOrDefault(t, t) };
                schemas.Add(def);
            }
            else if (_contributorsByTopic.TryGetValue(t, out var contributor))
            {
                var def = contributor.BuildSchemaDefinition();
                if (def is not null)
                    schemas.Add(def with { DisplayName = def.DisplayName ?? contributor.DisplayName });
            }
        }

        IReadOnlyDictionary<string, string>? icons = query.IncludeIcons
            ? _iconProvider.GetIcons(requested.Count == 0 ? null : activeTopics)
            : null;
        IReadOnlyDictionary<string, IReadOnlyList<TopicFieldSpec>>? nestedTypes = query.IncludeNested
            ? BuildNestedTypes(activeTopics, includeAll: requested.Count == 0)
            : null;
        JsonElement? sessionIrJsonSchema = query.IncludeJsonSchema
            ? BuildStrictSessionIrJsonSchema(_specRegistry)
            : null;

        return Task.FromResult(Result<GetSchemaResponse>.Success(
            new GetSchemaResponse(
                activeTopics,
                schemas,
                icons,
                SchemaVersion: ProtocolVersions.SessionIrSchemaVersion,
                NestedTypes: nestedTypes,
                SessionIrJsonSchema: sessionIrJsonSchema)));
    }

    public static JsonElement BuildStrictSessionIrJsonSchema(IContentSpecRegistry? registry = null)
    {
        var activeRegistry = registry ?? ContentSpecRegistry.Default;
        var defs = new JsonObject
        {
            ["slug"] = new JsonObject
            {
                ["type"] = "string",
                ["pattern"] = RefKeyValidator.Pattern,
                ["maxLength"] = RefKeyValidator.MaxLength
            },
            ["layoutOverrides"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = new JsonObject { ["type"] = "string" }
            },
            ["normalizedRect"] = new JsonObject
            {
                ["type"] = "array",
                ["minItems"] = 4,
                ["maxItems"] = 4,
                ["items"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 }
            }
        };

        var knownNestedTypes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in activeRegistry.All)
        {
            foreach (var (nestedName, fields) in module.NestedTypes)
            {
                if (knownNestedTypes.Add(nestedName))
                    defs[nestedName] = BuildObjectSchemaFromFields(fields, knownNestedTypes, nestedName);
            }
        }

        // Second pass ensures nested types referencing other nested types resolve $ref cleanly
        foreach (var module in activeRegistry.All)
        {
            foreach (var (nestedName, fields) in module.NestedTypes)
                defs[nestedName] = BuildObjectSchemaFromFields(fields, knownNestedTypes, nestedName);
        }

        var specAllOf = new JsonArray();
        foreach (var module in activeRegistry.All)
        {
            var topic = module.Topic;
            var defName = $"specData_{topic.Replace('-', '_')}";
            defs[defName] = BuildSpecDataJsonSchema(module, knownNestedTypes);

            var thenObj = new JsonObject
            {
                ["properties"] = new JsonObject
                {
                    ["data"] = new JsonObject { ["$ref"] = $"#/$defs/{defName}" }
                }
            };

            if (!ContentTopicCatalog.SupportsBodyFile(topic))
            {
                thenObj["required"] = new JsonArray("data");
                thenObj["not"] = new JsonObject { ["required"] = new JsonArray("bodyFile") };
            }

            specAllOf.Add(new JsonObject
            {
                ["if"] = new JsonObject
                {
                    ["properties"] = new JsonObject
                    {
                        ["topic"] = new JsonObject { ["const"] = topic }
                    },
                    ["required"] = new JsonArray("topic")
                },
                ["then"] = thenObj
            });
        }

        defs["component"] = new JsonObject
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new JsonArray("kind", "title", "specs"),
            ["properties"] = new JsonObject
            {
                ["id"] = new JsonObject { ["$ref"] = "#/$defs/slug" },
                ["kind"] = new JsonObject { ["enum"] = new JsonArray("article", "quiz", "caseStudy") },
                ["title"] = new JsonObject { ["type"] = "string", ["minLength"] = 1 },
                ["quizType"] = new JsonObject { ["enum"] = new JsonArray(Enum.GetNames<QuizType>().Select(static n => (JsonNode)JsonValue.Create(n.ToLowerInvariant())!).ToArray()) },
                ["layoutOverrides"] = new JsonObject { ["$ref"] = "#/$defs/layoutOverrides" },
                ["specs"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject { ["$ref"] = "#/$defs/spec" }
                }
            },
            ["allOf"] = new JsonArray(
                new JsonObject
                {
                    ["if"] = new JsonObject
                    {
                        ["properties"] = new JsonObject { ["kind"] = new JsonObject { ["const"] = "article" } },
                        ["required"] = new JsonArray("kind")
                    },
                    ["then"] = new JsonObject
                    {
                        ["not"] = new JsonObject { ["required"] = new JsonArray("quizType") },
                        ["properties"] = new JsonObject
                        {
                            ["specs"] = new JsonObject
                            {
                                ["items"] = new JsonObject
                                {
                                    ["properties"] = new JsonObject
                                    {
                                        ["topic"] = new JsonObject
                                        {
                                            ["enum"] = new JsonArray(ContentTopicCatalog.ArticleTopics.Select(t => (JsonNode)t).ToArray())
                                        }
                                    }
                                }
                            }
                        }
                    }
                },
                new JsonObject
                {
                    ["if"] = new JsonObject
                    {
                        ["properties"] = new JsonObject { ["kind"] = new JsonObject { ["const"] = "quiz" } },
                        ["required"] = new JsonArray("kind")
                    },
                    ["then"] = new JsonObject
                    {
                        ["properties"] = new JsonObject
                        {
                            ["specs"] = new JsonObject
                            {
                                ["items"] = new JsonObject
                                {
                                    ["properties"] = new JsonObject
                                    {
                                        ["topic"] = new JsonObject
                                        {
                                            ["enum"] = new JsonArray(ContentTopicCatalog.QuizTopics.Select(t => (JsonNode)t).ToArray())
                                        }
                                    }
                                }
                            }
                        }
                    }
                },
                new JsonObject
                {
                    ["if"] = new JsonObject
                    {
                        ["properties"] = new JsonObject { ["kind"] = new JsonObject { ["const"] = "caseStudy" } },
                        ["required"] = new JsonArray("kind")
                    },
                    ["then"] = new JsonObject
                    {
                        ["not"] = new JsonObject { ["required"] = new JsonArray("quizType") },
                        ["properties"] = new JsonObject
                        {
                            ["specs"] = new JsonObject
                            {
                                ["items"] = new JsonObject
                                {
                                    ["properties"] = new JsonObject
                                    {
                                        ["topic"] = new JsonObject
                                        {
                                            ["enum"] = new JsonArray(ContentTopicCatalog.AllTopics.Select(t => (JsonNode)t).ToArray())
                                        }
                                    }
                                },
                                ["contains"] = new JsonObject
                                {
                                    ["properties"] = new JsonObject
                                    {
                                        ["topic"] = new JsonObject
                                        {
                                            ["enum"] = new JsonArray(ContentTopicCatalog.QuizTopics.Select(t => (JsonNode)t).ToArray())
                                        }
                                    },
                                    ["required"] = new JsonArray("topic")
                                }
                            }
                        }
                    }
                })
        };

        defs["spec"] = new JsonObject
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new JsonArray("topic"),
            ["properties"] = new JsonObject
            {
                ["id"] = new JsonObject { ["$ref"] = "#/$defs/slug" },
                ["topic"] = new JsonObject { ["enum"] = new JsonArray(ContentTopicCatalog.AllTopics.Select(t => (JsonNode)t).ToArray()) },
                ["subtype"] = new JsonObject { ["type"] = "string" },
                ["notes"] = new JsonObject { ["type"] = "string" },
                ["bodyFile"] = new JsonObject { ["type"] = "string", ["minLength"] = 1 },
                ["data"] = new JsonObject { ["type"] = "object" },
                ["layoutOverrides"] = new JsonObject { ["$ref"] = "#/$defs/layoutOverrides" }
            },
            ["allOf"] = specAllOf
        };

        var schema = new JsonObject
        {
            ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
            ["$id"] = "https://meloberry.local/schemas/session-ir-0.0.schema.json",
            ["title"] = "Meloberry Canonical Session IR v0.0",
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new JsonArray("schemaVersion", "title", "components"),
            ["properties"] = new JsonObject
            {
                ["schemaVersion"] = new JsonObject { ["const"] = ProtocolVersions.SessionIrSchemaVersion },
                ["title"] = new JsonObject { ["type"] = "string", ["minLength"] = 1 },
                ["description"] = new JsonObject { ["type"] = "string" },
                ["components"] = new JsonObject
                {
                    ["type"] = "array",
                    ["minItems"] = 1,
                    ["items"] = new JsonObject { ["$ref"] = "#/$defs/component" }
                }
            },
            ["$defs"] = defs
        };

        return WorkspaceIrProjector.ToJsonElement(schema);
    }

    private static JsonObject BuildSpecDataJsonSchema(IContentSpecModule module, HashSet<string> knownNestedTypes)
    {
        var def = module.BuildSchemaDefinition();
        var topic = module.Topic;
        bool isLink = string.Equals(topic, "link", StringComparison.OrdinalIgnoreCase);

        var dataFields = def.Fields
            .Where(f => !string.Equals(f.Name, "topic", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(f.Name, "layoutOverrides", StringComparison.OrdinalIgnoreCase) &&
                        (isLink || !string.Equals(f.Name, "id", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var props = new JsonObject();
        var required = new JsonArray();
        bool supportsBodyFile = ContentTopicCatalog.SupportsBodyFile(topic);

        foreach (var field in dataFields)
        {
            props[field.Name] = BuildFieldJsonSchema(field, knownNestedTypes, contextName: topic);

            if (!field.Required)
                continue;

            // Body fields may be supplied externally via spec.bodyFile
            if (supportsBodyFile && field.Name is "text" or "headers" or "rows")
                continue;
            // MCQ allows image-only prompt via imagePath
            if (string.Equals(topic, "mcq", StringComparison.OrdinalIgnoreCase) && field.Name == "text")
                continue;

            required.Add(field.Name);
        }

        var obj = new JsonObject
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["properties"] = props
        };
        if (required.Count > 0)
            obj["required"] = required;

        if (string.Equals(topic, "relabel", StringComparison.OrdinalIgnoreCase))
        {
            obj["oneOf"] = new JsonArray(
                new JsonObject { ["required"] = new JsonArray("masksPath") },
                new JsonObject { ["required"] = new JsonArray("boxes") });
        }
        else if (string.Equals(topic, "mcq", StringComparison.OrdinalIgnoreCase))
        {
            obj["anyOf"] = new JsonArray(
                new JsonObject { ["required"] = new JsonArray("text") },
                new JsonObject { ["required"] = new JsonArray("imagePath") });
        }

        return obj;
    }

    private static JsonObject BuildObjectSchemaFromFields(
        IReadOnlyList<TopicFieldSpec> fields,
        HashSet<string> knownNestedTypes,
        string nestedName)
    {
        var props = new JsonObject();
        var required = new JsonArray();
        foreach (var f in fields)
        {
            props[f.Name] = BuildFieldJsonSchema(f, knownNestedTypes, nestedName);
            if (f.Required)
                required.Add(f.Name);
        }

        var obj = new JsonObject
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["properties"] = props
        };
        if (required.Count > 0)
            obj["required"] = required;
        return obj;
    }

    private static JsonObject BuildFieldJsonSchema(
        TopicFieldSpec field,
        HashSet<string> knownNestedTypes,
        string contextName)
    {
        if (string.Equals(field.Name, "rect", StringComparison.Ordinal))
            return new JsonObject { ["$ref"] = "#/$defs/normalizedRect" };

        if (string.Equals(field.Name, "rects", StringComparison.Ordinal))
        {
            return new JsonObject
            {
                ["type"] = "array",
                ["minItems"] = 1,
                ["items"] = new JsonObject { ["$ref"] = "#/$defs/normalizedRect" }
            };
        }

        if (string.Equals(field.Name, "include", StringComparison.Ordinal) &&
            string.Equals(contextName, "relabel", StringComparison.OrdinalIgnoreCase))
        {
            return new JsonObject
            {
                ["type"] = "array",
                ["items"] = new JsonObject
                {
                    ["oneOf"] = new JsonArray(
                        new JsonObject { ["type"] = "string" },
                        new JsonObject
                        {
                            ["type"] = "object",
                            ["additionalProperties"] = false,
                            ["properties"] = new JsonObject
                            {
                                ["label"] = new JsonObject { ["type"] = "string" },
                                ["masks"] = new JsonObject
                                {
                                    ["type"] = "array",
                                    ["minItems"] = 1,
                                    ["items"] = new JsonObject { ["type"] = "string" }
                                }
                            },
                            ["required"] = new JsonArray("masks")
                        })
                }
            };
        }

        var rawType = (field.Type ?? "string").Trim();
        JsonObject schema;

        if (rawType.StartsWith("array<", StringComparison.Ordinal) && rawType.EndsWith('>'))
        {
            var inner = rawType[6..^1].Trim();
            schema = new JsonObject
            {
                ["type"] = "array",
                ["items"] = BuildInnerTypeSchema(inner, knownNestedTypes)
            };
        }
        else if (knownNestedTypes.Contains(rawType))
        {
            return new JsonObject { ["$ref"] = $"#/$defs/{rawType}" };
        }
        else if (rawType.StartsWith("object<string,string>", StringComparison.Ordinal))
        {
            schema = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = new JsonObject { ["type"] = "string" }
            };
        }
        else
        {
            schema = rawType switch
            {
                "boolean" => new JsonObject { ["type"] = "boolean" },
                "integer" => new JsonObject { ["type"] = "integer" },
                "number" => new JsonObject { ["type"] = "number" },
                "object" => new JsonObject { ["type"] = "object" },
                _ => new JsonObject { ["type"] = "string" }
            };
        }

        if (field.AllowedValues is { Count: > 0 })
            schema["enum"] = new JsonArray(field.AllowedValues.Select(v => (JsonNode)v).ToArray());
        if (field.MinValue.HasValue)
            schema["minimum"] = field.MinValue.Value;
        if (field.MaxValue.HasValue)
            schema["maximum"] = field.MaxValue.Value;
        if (field.MaxLength.HasValue)
            schema["maxLength"] = field.MaxLength.Value;
        if (!string.IsNullOrWhiteSpace(field.Pattern))
            schema["pattern"] = field.Pattern;

        return schema;
    }

    private static JsonObject BuildInnerTypeSchema(string innerType, HashSet<string> knownNestedTypes)
    {
        if (innerType.StartsWith("array<", StringComparison.Ordinal) && innerType.EndsWith('>'))
        {
            var nested = innerType[6..^1].Trim();
            return new JsonObject
            {
                ["type"] = "array",
                ["items"] = BuildInnerTypeSchema(nested, knownNestedTypes)
            };
        }

        if (knownNestedTypes.Contains(innerType))
            return new JsonObject { ["$ref"] = $"#/$defs/{innerType}" };

        return innerType switch
        {
            "boolean" => new JsonObject { ["type"] = "boolean" },
            "integer" => new JsonObject { ["type"] = "integer" },
            "number" => new JsonObject { ["type"] = "number" },
            "object" => new JsonObject { ["type"] = "object" },
            _ => new JsonObject { ["type"] = "string" }
        };
    }

    private IReadOnlyList<string>? ExpandGroupToken(string groupToken) =>
        groupToken switch
        {
            "@content" => _topicCatalog.Where(t => t.Scope == "content").Select(t => t.Topic).ToList(),
            "@containers" => _topicCatalog.Where(t => t.Category == "container").Select(t => t.Topic).ToList(),
            "@blocks" => _topicCatalog.Where(t => t.Category == "block").Select(t => t.Topic).ToList(),
            "@questions" => _topicCatalog.Where(t => t.Category == "question").Select(t => t.Topic).ToList(),
            "@other" => _topicCatalog.Where(t => t.Scope == "other").Select(t => t.Topic).ToList(),
            "@formats" => _topicCatalog.Where(t => t.Category == "format").Select(t => t.Topic).ToList(),
            "@workflows" => _topicCatalog.Where(t => t.Category == "workflow").Select(t => t.Topic).ToList(),
            _ => null
        };

    private IReadOnlyDictionary<string, IReadOnlyList<TopicFieldSpec>>? BuildNestedTypes(
        IReadOnlyList<string> activeTopics,
        bool includeAll)
    {
        var result = new Dictionary<string, IReadOnlyList<TopicFieldSpec>>(StringComparer.Ordinal);
        if (includeAll)
        {
            foreach (var module in _specRegistry.All)
            {
                foreach (var (name, fields) in module.NestedTypes)
                    result[name] = fields;
            }
            return result.Count > 0 ? result : null;
        }

        foreach (var topic in activeTopics)
        {
            if (_specRegistry.TryGetByTopic(topic, out var module))
            {
                foreach (var (name, fields) in module.NestedTypes)
                    result[name] = fields;
            }
            else if (string.Equals(topic, "article", StringComparison.OrdinalIgnoreCase) &&
                     _specRegistry.TryGetByTopic("link", out var linkMod))
            {
                foreach (var (name, fields) in linkMod.NestedTypes)
                    result[name] = fields;
            }
        }

        return result.Count > 0 ? result : null;
    }

    private static SchemaTopicDefinition BuildSessionSchema() =>
        new(
            Topic: "session",
            CompactSignature: """
                // Canonical Session IR root (schemaVersion: "0.0")
                { schemaVersion:"0.0", title:string, description?:string, components:[{ id?:slug, kind:"article"|"quiz"|"caseStudy", title:string, quizType?:"mcq"|"flashcard"|"mixed", layoutOverrides?:Record<string,string>, specs:[Spec] }] }
                """,
            Command: "mby check ./session.json | mby session save ./session.json | mby build ./session.json -o <webDir>",
            Summary: "Study session JSON root.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                new("schemaVersion", "string", true, $"Must be '{ProtocolVersions.SessionIrSchemaVersion}'.", [ProtocolVersions.SessionIrSchemaVersion]),
                new("title", "string", true, "Non-empty session title."),
                new("description", "string", false, "Optional session description."),
                new("components", "array<component>", true, "Non-empty ordered list of article, quiz, or caseStudy components.")
            ],
            Example: new
            {
                schemaVersion = ProtocolVersions.SessionIrSchemaVersion,
                title = "Physics: Kinematics",
                description = "Motion and acceleration",
                components = new object[]
                {
                    new { id = "equations", kind = "article", title = "Equations", specs = new object[] { new { id = "intro", topic = "text", data = new { text = "# Kinematics\n\n$$v = u + at$$" } } } },
                    new { id = "check", kind = "quiz", title = "Check", specs = new object[] { new { id = "q1", topic = "mcq", data = new { text = "SI unit of force?", options = new object[] { new { text = "N", isCorrect = true }, new { text = "J", isCorrect = false } } } } } }
                }
            },
            Scope: "content",
            Category: "container");

    private static SchemaTopicDefinition BuildArticleSchema() =>
        new(
            Topic: "article",
            CompactSignature: """
                // Article component inside session.components[]
                { id?:slug, kind:"article", title:string, layoutOverrides?:Record<string,string>, specs:[text|image|callout|table|diagram-explore|reveal|link] }
                """,
            Command: "Inside session.components[]",
            Summary: "Article component containing ordered article block specs (text, image, callout, table, diagram-explore, reveal, link).",
            DisallowUnmappedProperties: true,
            Fields:
            [
                new("id", "string", false, "Optional slug.", null, RefKeyValidator.MaxLength, RefKeyValidator.Pattern),
                new("kind", "string", true, "Must be 'article'.", ["article"]),
                new("title", "string", true, "Non-empty article title."),
                new("layoutOverrides", "object<string,string>", false, "Bounded article layout overrides."),
                new("specs", "array<spec>", true, "Ordered article block specs.")
            ],
            Example: new
            {
                id = "overview",
                kind = "article",
                title = "Overview",
                specs = new object[] { new { id = "intro", topic = "text", bodyFile = "content/intro.md" } }
            },
            Scope: "content",
            Category: "container");

    private static SchemaTopicDefinition BuildQuizSchema() =>
        new(
            Topic: "quiz",
            CompactSignature: """
                // Quiz component inside session.components[]
                { id?:slug, kind:"quiz", title:string, quizType?:"mcq"|"flashcard"|"mixed", layoutOverrides?:Record<string,string>, specs:[mcq|flashcard|fill-blank|assertion-reason|spot-error|diff|mechanism|relabel|classify|match|numeric] }
                """,
            Command: "Inside session.components[]",
            Summary: "Quiz component containing ordered quiz question specs.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                new("id", "string", false, "Optional slug.", null, RefKeyValidator.MaxLength, RefKeyValidator.Pattern),
                new("kind", "string", true, "Must be 'quiz'.", ["quiz"]),
                new("title", "string", true, "Non-empty quiz title."),
                new("quizType", "string", false, "Quiz mode (default 'mixed').", Enum.GetNames<QuizType>().Select(static n => n.ToLowerInvariant()).ToArray()),
                new("layoutOverrides", "object<string,string>", false, "Bounded quiz layout overrides."),
                new("specs", "array<spec>", true, "Ordered quiz question specs.")
            ],
            Example: new
            {
                id = "recall-drill",
                kind = "quiz",
                title = "Recall Drill",
                specs = new object[]
                {
                    new { id = "q1", topic = "numeric", data = new { prompt = "Half-life (h)?", answer = 4.5, tolerance = 10, toleranceMode = "percent", unit = "h" } }
                }
            },
            Scope: "content",
            Category: "container");

    private static SchemaTopicDefinition BuildSessionIrSchema() =>
        new(
            Topic: "session-ir",
            CompactSignature: """
                // Session JSON format (schemaVersion: "0.0") + plain .md prose via bodyFile
                // Strict JSON: no unmapped keys, no comments, no trailing commas; inline {{primary | alias}} and [~~wrong~~ -> fix]
                """,
            Command: "mby check ./session.json | mby session save ./session.json | mby build ./session.json -o <webDir>",
            Summary: "Strict session.json authoring format with optional plain .md bodyFile references for prose and GFM pipe tables.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                new("schemaVersion", "string", true, $"Must be '{ProtocolVersions.SessionIrSchemaVersion}'.", [ProtocolVersions.SessionIrSchemaVersion]),
                new("title", "string", true, "Explicit non-empty session title."),
                new("description", "string", false, "Optional session description."),
                new("components", "array<component>", true, "Ordered article, quiz, and caseStudy components, each with explicit kind, title, and specs[].")
            ],
            Example: new
            {
                schemaVersion = ProtocolVersions.SessionIrSchemaVersion,
                title = "Autonomic Pharmacology",
                components = new object[]
                {
                    new { id = "overview", kind = "article", title = "Overview", specs = new object[] { new { id = "intro", topic = "text", bodyFile = "content/intro.md" } } }
                }
            },
            Scope: "other",
            Category: "format");
}
