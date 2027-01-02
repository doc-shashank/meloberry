namespace Meloberry.Infrastructure.WebApp.Contracts;

internal sealed record TableRenderModel(
    string? Title,
    string? CaptionHtml,
    bool StickyFirstCol,
    List<int> HideableCols,
    List<string> HeadersHtml,
    List<string> Alignments,
    List<List<string>> RowsHtml,
    string? FootnoteHtml,
    string? TitleHtml = null);

internal sealed record McqRenderModel(
    string PromptHtml,
    bool IsMultiCorrect,
    List<McqOptionRenderModel> Options,
    string? ImagePath = null,
    string? ExplanationHtml = null,
    bool ShuffleOptions = false);

internal sealed record McqOptionRenderModel(
    int Index,
    string? TextHtml,
    string? ImagePath,
    bool IsCorrect,
    string? ExplanationHtml = null);

internal sealed record FlashcardRenderModel(
    FlashcardSideRenderModel Front,
    FlashcardSideRenderModel Back);

internal sealed record FlashcardSideRenderModel(
    string? TextHtml,
    string? ImagePath,
    string Position);

internal sealed record FillBlankSlotRenderModel(
    int Index,
    List<string> Answers,
    string? PrimaryAnswerHtml = null);

internal sealed record FillBlankRenderModel(
    string PromptHtml,
    List<FillBlankSlotRenderModel> Blanks,
    bool Fuzzy,
    bool CaseSensitive,
    string? ExplanationHtml,
    string? Placeholder = null,
    string? ImagePath = null);

internal sealed record AssertionReasonCustomOptionRenderModel(
    string Code,
    string LabelHtml);

internal sealed record AssertionReasonRenderModel(
    string AssertionHtml,
    string ReasonHtml,
    string Answer,
    string Scheme,
    string? ExplanationHtml,
    string? ImagePath = null,
    List<AssertionReasonCustomOptionRenderModel>? CustomOptions = null);

internal sealed record SpotErrorSegmentRenderModel(
    int? SpanIndex,
    string Html,
    bool IsCandidate,
    bool IsError,
    List<string>? Corrections,
    string? PrimaryCorrectionHtml = null);

internal sealed record SpotErrorRenderModel(
    List<SpotErrorSegmentRenderModel> Segments,
    bool RequireFix,
    bool AllowNoError,
    bool NoError,
    string? ExplanationHtml,
    string? ImagePath = null);

internal sealed record DiffCellRenderModel(
    int RowIndex,
    int ColIndex,
    int SlotIndex,
    bool IsBlank,
    List<string>? Answers,
    string? PrimaryAnswerHtml,
    bool IsError,
    List<string>? Corrections,
    string? PrimaryCorrectionHtml);

internal sealed record DifferentiationRenderModel(
    string Mode,
    string? Title,
    string? TitleHtml,
    bool Bank,
    bool Fuzzy,
    bool CaseSensitive,
    bool AllowNoError,
    List<string> HeadersHtml,
    List<string>? Alignments,
    List<List<string>> RowsHtml,
    List<List<string>>? RowsRaw,
    List<DiffCellRenderModel> SpecialCells,
    string? ExplanationHtml,
    string? Placeholder = null,
    List<string>? DistractorsHtml = null,
    List<string>? DistractorsRaw = null,
    bool RequireFix = false,
    bool ShuffleBank = true);

internal sealed record MechanismStepRenderModel(
    int StepId,
    int OrderGroup,
    string Html,
    bool IsDistractor);

internal sealed record MechanismRenderModel(
    string? Title,
    string? TitleHtml,
    List<MechanismStepRenderModel> Steps,
    string? ExplanationHtml,
    string? ImagePath = null,
    bool ShowTargetCount = false,
    bool ShuffleBank = true);

internal sealed record RelabelBoxRenderModel(
    int Index,
    string Label,
    List<string> Aliases,
    double X,
    double Y,
    double W,
    double H,
    List<List<double>>? Rects = null);

internal sealed record RelabelRenderModel(
    string ImagePath,
    string? PromptHtml,
    string Mode,
    string Style,
    bool Fuzzy,
    bool CaseSensitive,
    List<RelabelBoxRenderModel> Boxes,
    List<string> Distractors,
    string? ExplanationHtml,
    List<List<double>>? AvoidRects = null,
    bool UniformMaskWidth = false,
    bool ShuffleBank = true);

internal sealed record DiagramHotspotRenderModel(
    int Index,
    string Label,
    string NoteHtml,
    double X,
    double Y,
    double W,
    double H,
    List<List<double>>? Rects = null);

internal sealed record DiagramExploreRenderModel(
    string ImagePath,
    string? Title,
    string? TitleHtml,
    string? CaptionHtml,
    string? Alt,
    List<DiagramHotspotRenderModel> Hotspots,
    List<List<double>>? AvoidRects = null);

internal sealed record RevealStepRenderModel(
    int Index,
    string HeadingHtml,
    string BodyHtml);

internal sealed record RevealBlockRenderModel(
    string? Title,
    string? TitleHtml,
    bool ShowFirst,
    List<RevealStepRenderModel> Steps);

internal sealed record ClassifyBucketRenderModel(
    int BucketId,
    string NameHtml);

internal sealed record ClassifyItemRenderModel(
    int ItemId,
    int? BucketId,
    string? Html,
    string? ImagePath = null,
    bool IsDistractor = false);

internal sealed record ClassifyRenderModel(
    string? Title,
    string? TitleHtml,
    List<ClassifyBucketRenderModel> Buckets,
    List<ClassifyItemRenderModel> Items,
    string? ExplanationHtml,
    bool ShuffleBank = true);

internal sealed record MatchPairRenderModel(
    int PairId,
    string? LeftHtml,
    string? RightHtml,
    string? LeftImagePath = null,
    string? RightImagePath = null);

internal sealed record MatchBankOptionRenderModel(
    int OptionId,
    string? Html,
    int? CorrectPairId,
    string? ImagePath = null);

internal sealed record MatchRenderModel(
    string? Title,
    string? TitleHtml,
    List<MatchPairRenderModel> Pairs,
    List<MatchBankOptionRenderModel> RightPool,
    string? ExplanationHtml,
    string? LeftHeaderHtml = null,
    string? RightHeaderHtml = null,
    bool ShuffleBank = true);

internal sealed record NumericRenderModel(
    string PromptHtml,
    double Answer,
    double Tolerance,
    string ToleranceMode,
    string? Unit,
    string? Placeholder,
    string? ImagePath,
    string? ExplanationHtml,
    List<string>? UnitAliases = null,
    string ImagePosition = "above");

internal sealed record FreeRecallRenderModel(
    string PromptHtml,
    string ModelAnswerHtml,
    List<string>? KeyPointsHtml,
    string? Placeholder,
    string? ImagePath,
    string ImagePosition,
    string? ExplanationHtml);
