using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs.Ir;

namespace Meloberry.Application.ContentSpecs;

public sealed record InspectIdMapDto(
    string Id,
    string? Path = null,
    string? Ref = null,
    IReadOnlyList<InspectIdMapDto>? Components = null,
    IReadOnlyList<InspectIdMapDto>? Blocks = null,
    IReadOnlyList<InspectIdMapDto>? Questions = null);

internal static class WorkspaceSpecProjector
{
    public static (JsonObject Spec, InspectIdMapDto IdMap) ProjectSession(StudySession session)
    {
        var spec = new JsonObject
        {
            ["kind"] = "session"
        };
        SpecModuleHelpers.AddIfNotEmpty(spec, "name", session.Name);
        SpecModuleHelpers.AddIfNotEmpty(spec, "description", session.Description);

        var compsArr = new JsonArray();
        var compMaps = new List<InspectIdMapDto>(session.Components.Count);
        foreach (var comp in session.Components)
        {
            var (compSpec, compMap) = ProjectComponent(comp);
            compsArr.Add(compSpec);
            compMaps.Add(compMap);
        }
        spec["components"] = compsArr;

        var idMap = new InspectIdMapDto(session.Id, Components: compMaps);
        return (spec, idMap);
    }

    public static (JsonObject Spec, InspectIdMapDto IdMap) ProjectQuiz(Quiz quiz)
    {
        var spec = new JsonObject
        {
            ["kind"] = "quiz",
            ["quizType"] = quiz.Type.ToString().ToLowerInvariant()
        };
        SpecModuleHelpers.AddIfNotEmpty(spec, "name", quiz.Name);
        SpecModuleHelpers.AddIfNotEmpty(spec, "description", quiz.Description);

        var qArr = new JsonArray();
        var qMaps = new List<InspectIdMapDto>(quiz.Questions.Count);
        foreach (var q in quiz.Questions)
        {
            var path = $"q{q.Index}";
            qArr.Add(ProjectQuestion(q));
            qMaps.Add(new InspectIdMapDto(q.Id, Path: path, Ref: q.RefKey));
        }
        spec["questions"] = qArr;

        var idMap = new InspectIdMapDto(quiz.Id, Questions: qMaps);
        return (spec, idMap);
    }

    public static (JsonObject Spec, InspectIdMapDto IdMap) ProjectComponent(SessionComponent component)
    {
        string path = $"c{component.Index}";
        string kind = component.Kind == ComponentKind.Article ? "article" : "quiz";
        var spec = new JsonObject
        {
            ["kind"] = kind
        };
        SpecModuleHelpers.AddIfNotEmpty(spec, "ref", component.RefKey);
        SpecModuleHelpers.AddIfNotEmpty(spec, "title", component.Title);

        if (component.Kind == ComponentKind.Quiz && component.Quiz is not null)
            spec["quizType"] = component.Quiz.Type.ToString().ToLowerInvariant();

        AddLayoutOverrides(spec, component.LayoutOverrides);

        List<InspectIdMapDto>? blockMaps = null;
        List<InspectIdMapDto>? questionMaps = null;

        if (component.Kind == ComponentKind.Article)
        {
            if (component.LinkCards.Count > 0)
            {
                var linksArr = new JsonArray();
                foreach (var card in component.LinkCards)
                {
                    var cardObj = new JsonObject { ["id"] = card.Id };
                    SpecModuleHelpers.AddIfNotEmpty(cardObj, "title", card.Title);
                    SpecModuleHelpers.AddIfNotEmpty(cardObj, "text", card.Text);
                    SpecModuleHelpers.AddIfNotEmpty(cardObj, "imagePath", card.ImagePath);
                    linksArr.Add(cardObj);
                }
                spec["links"] = linksArr;
            }

            var blocksArr = new JsonArray();
            blockMaps = new List<InspectIdMapDto>(component.ArticleBlocks.Count);
            foreach (var block in component.ArticleBlocks)
            {
                var bPath = $"{path}.b{block.Index}";
                blocksArr.Add(ProjectBlock(block));
                blockMaps.Add(new InspectIdMapDto(block.Id, Path: bPath, Ref: block.RefKey));
            }
            spec["blocks"] = blocksArr;
        }
        else if (component.Quiz is not null)
        {
            var questionsArr = new JsonArray();
            questionMaps = new List<InspectIdMapDto>(component.Quiz.Questions.Count);
            foreach (var q in component.Quiz.Questions)
            {
                var qPath = $"{path}.q{q.Index}";
                questionsArr.Add(ProjectQuestion(q));
                questionMaps.Add(new InspectIdMapDto(q.Id, Path: qPath, Ref: q.RefKey));
            }
            spec["questions"] = questionsArr;
        }

        var idMap = new InspectIdMapDto(
            component.Id,
            Path: path,
            Ref: component.RefKey,
            Blocks: blockMaps,
            Questions: questionMaps);
        return (spec, idMap);
    }

    public static (JsonObject Spec, InspectIdMapDto IdMap) ProjectArticleBlock(ArticleBlock block, string path) =>
        (ProjectBlock(block), new InspectIdMapDto(block.Id, Path: path, Ref: block.RefKey));

    public static (JsonObject Spec, InspectIdMapDto IdMap) ProjectQuestionWithIdMap(Question question, string path) =>
        (ProjectQuestion(question), new InspectIdMapDto(question.Id, Path: path, Ref: question.RefKey));

    private static JsonObject ProjectBlock(ArticleBlock block)
    {
        if (ContentSpecRegistry.Default.TryGetByBlockKind(block.Kind, out var module))
            return module.ProjectBlockSpec(block);

        var obj = new JsonObject { ["kind"] = "text" };
        SpecModuleHelpers.AddIfNotEmpty(obj, "ref", block.RefKey);
        obj["text"] = block.TextContent ?? string.Empty;
        return obj;
    }

    private static JsonObject ProjectQuestion(Question question, bool isCaseSubQuestion = false)
    {
        var obj = new JsonObject
        {
            ["type"] = Question.ToWireString(question.Type)
        };
        if (!isCaseSubQuestion)
        {
            SpecModuleHelpers.AddIfNotEmpty(obj, "ref", question.RefKey);
            AddLayoutOverrides(obj, question.LayoutOverrides);
        }

        if (ContentSpecRegistry.Default.TryGetByQuestionType(question.Type, out var module))
            module.ProjectQuestionSpec(question, obj, ProjectQuestion);

        return obj;
    }

    private static void AddLayoutOverrides(JsonObject obj, IReadOnlyDictionary<string, string> overrides)
    {
        if (overrides.Count == 0) return;
        var ovObj = new JsonObject();
        foreach (var kv in overrides)
            ovObj[kv.Key] = kv.Value;
        obj["layoutOverrides"] = ovObj;
    }
}
