using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.ContentSpecs;

public static class ComponentErrors
{
    public static Error NotFound(string componentId) => new("Component.NotFound", $"Component '{componentId}' was not found.", ErrorType.NotFound);
    public static Error InvalidType(string type) => new("Component.InvalidType", $"Invalid component type '{type}'. Supported types: 'mcq', 'flashcard', 'mixed', 'quiz', 'article'.", ErrorType.Validation);
    public static Error WrongKind(string componentId, string expectedKind) => new("Component.WrongKind", $"Component '{componentId}' is not a {expectedKind} component.", ErrorType.Conflict);
    public static Error EmptyTitle() => new("Component.EmptyTitle", "Component title cannot be empty.", ErrorType.Validation);
}

public static class ArticleErrors
{
    public static Error BlockNotFound(string artCompId) => new("ArticleBlock.NotFound", $"Article block '{artCompId}' was not found.", ErrorType.NotFound);
    public static Error WrongBlockKind(string artCompId, string expectedKind) => new("ArticleBlock.WrongBlockKind", $"Article block '{artCompId}' is not a {expectedKind} block.", ErrorType.Conflict);
    public static Error EmptyContent() => new("ArticleBlock.EmptyContent", "Article text block content cannot be empty.", ErrorType.Validation);
    public static Error EmptyImagePath() => new("ArticleBlock.EmptyImagePath", "Article image block path cannot be empty.", ErrorType.Validation);
    public static Error InvalidCalloutTone(string rawTone) => new("ArticleBlock.InvalidCalloutTone", $"Invalid callout tone '{rawTone}'. Supported tones: 'pearl', 'clinical', 'warning'.", ErrorType.Validation, Hint: "Set tone to 'pearl', 'clinical', or 'warning'.");
    public static Error EmptyCalloutContent() => new("ArticleBlock.EmptyCalloutContent", "Callout block text content cannot be empty.", ErrorType.Validation);
    public static Error InvalidTablePayload(string reason) => new("ArticleBlock.InvalidTablePayload", $"Invalid table block payload: {reason}", ErrorType.Validation);
    public static Error InvalidDiagramExplorePayload(string reason) => new("ArticleBlock.InvalidDiagramExplorePayload", $"Invalid diagram-explore block payload: {reason}", ErrorType.Validation);
    public static Error InvalidRevealPayload(string reason) => new("ArticleBlock.InvalidRevealPayload", $"Invalid reveal block payload: {reason}", ErrorType.Validation);
}

public static class QuizErrors
{
    public static Error NotFound(string quizId) => new("Quiz.NotFound", $"Quiz '{quizId}' was not found.", ErrorType.NotFound);
    public static Error InvalidType(string quizType) => new("Quiz.InvalidType", $"Invalid quiz type '{quizType}'. Supported types: 'mcq', 'flashcard', 'mixed'.", ErrorType.Validation);
    public static Error EmptyName() => new("Quiz.EmptyName", "Quiz name cannot be empty.", ErrorType.Validation);
    public static Error QuestionTypeMismatch(string quizId, string quizType, string questionType) =>
        new("Quiz.QuestionTypeMismatch", $"Quiz '{quizId}' has quizType '{quizType}' and cannot contain '{questionType}' questions.", ErrorType.Validation, Hint: "Change quizType to 'mixed' or match the question type to the quiz type.");
    public static Error TooManyQuestions(string quizId, int maxQuestions) =>
        new("Quiz.TooManyQuestions", $"Quiz '{quizId}' cannot contain more than {maxQuestions} questions.", ErrorType.Validation, Hint: $"Split questions across multiple quiz components (max {maxQuestions} per quiz).");
}

public static class QuestionErrors
{
    public static Error NotFound(string questionId) => new("Question.NotFound", $"Question '{questionId}' was not found.", ErrorType.NotFound);
    public static Error InvalidType(string type) => new("Question.InvalidType", $"Invalid question type '{type}'. Supported types: 'mcq', 'flashcard', 'fill-blank', 'assertion-reason', 'spot-error', 'diff', 'mechanism', 'relabel', 'case', 'classify', 'match', 'numeric'.", ErrorType.Validation);
    public static Error InvalidMaxOptions(int requested) => new("Question.InvalidMaxOptions", $"Option count {requested} is invalid. Must be between 2 and 26.", ErrorType.Validation);
    public static Error CannotShrinkOptionNumBelowPopulated(int requested, int highestPopulatedIndex) => new("Question.CannotShrinkOptionNum", $"Cannot set max options to {requested} because option index {highestPopulatedIndex} already exists.", ErrorType.Conflict);
    public static Error OptionEmpty(int optionIndex) => new("Question.OptionEmpty", $"Option {optionIndex} must contain text, an image, or both.", ErrorType.Validation);
    public static Error OptionNotPopulated(int optionIndex) => new("Question.OptionNotPopulated", $"Option {optionIndex} has not been set yet and cannot be marked correct.", ErrorType.Conflict);
    public static Error CannotRevertToSingleWithMultipleCorrect(int correctCount) => new("Question.MultipleCorrectActive", $"Cannot convert to single-correct while {correctCount} options are marked correct.", ErrorType.Conflict);
    public static Error EmptyText() => new("Question.EmptyText", "Question text cannot be empty.", ErrorType.Validation);
    public static Error EmptyImagePath() => new("Question.EmptyImagePath", "Question image path cannot be empty.", ErrorType.Validation);
}

public static class LintErrors
{
    public static Error FailedLintCheck(string targetId, int errorCount, string summary, object? report = null) =>
        new("Lint.Failed", $"Export blocked: '{targetId}' failed mandatory lint check with {errorCount} error(s): {summary}", ErrorType.Validation, Data: report);
}
