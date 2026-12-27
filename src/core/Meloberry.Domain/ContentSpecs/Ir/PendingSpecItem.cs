using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.ContentSpecs.Ir;

/// <summary>
/// Persisted work-in-progress, empty, or lint-invalid spec authored in Studio and stored
/// alongside strict typed <see cref="ArticleBlock"/> / <see cref="Question"/> rows inside
/// the same <c>&lt;SessionId&gt;.db</c> SQLite database.
/// </summary>
public sealed class PendingSpecItem
{
    private PendingSpecItem(
        string id,
        string componentId,
        int sortIndex,
        string topic,
        string? subtype,
        SpecContentMode contentMode,
        string? rawDataJson,
        string? bodyFile,
        string? notes,
        string? refKey,
        int stageIndex,
        string? validationErrorCode,
        string? validationError)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(componentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(topic);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sortIndex);

        Id = id.Trim();
        ComponentId = componentId.Trim();
        SortIndex = sortIndex;
        Topic = topic.Trim().ToLowerInvariant();
        Subtype = string.IsNullOrWhiteSpace(subtype) ? null : subtype.Trim();
        ContentMode = contentMode;
        RawDataJson = string.IsNullOrWhiteSpace(rawDataJson) ? null : rawDataJson;
        BodyFile = string.IsNullOrWhiteSpace(bodyFile) ? null : bodyFile.Trim();
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        RefKey = string.IsNullOrWhiteSpace(refKey) ? null : refKey.Trim().ToLowerInvariant();
        StageIndex = Math.Max(0, stageIndex);
        ValidationErrorCode = string.IsNullOrWhiteSpace(validationErrorCode) ? null : validationErrorCode.Trim();
        ValidationError = string.IsNullOrWhiteSpace(validationError) ? null : validationError.Trim();
    }

    public string Id { get; private set; }
    public string ComponentId { get; private set; }
    public int SortIndex { get; private set; }
    public string Topic { get; private set; }
    public string? Subtype { get; private set; }
    public SpecContentMode ContentMode { get; private set; }
    public string? RawDataJson { get; private set; }
    public string? BodyFile { get; private set; }
    public string? Notes { get; private set; }
    public string? RefKey { get; private set; }
    public int StageIndex { get; private set; }
    public string? ValidationErrorCode { get; private set; }
    public string? ValidationError { get; private set; }

    public static PendingSpecItem Create(
        string id,
        string componentId,
        int sortIndex,
        string topic,
        string? subtype = null,
        SpecContentMode contentMode = SpecContentMode.None,
        string? rawDataJson = null,
        string? bodyFile = null,
        string? notes = null,
        string? refKey = null,
        int stageIndex = 0,
        string? validationErrorCode = null,
        string? validationError = null) =>
        new(
            id,
            componentId,
            Math.Max(1, sortIndex),
            topic,
            subtype,
            contentMode,
            rawDataJson,
            bodyFile,
            notes,
            refKey,
            stageIndex,
            validationErrorCode,
            validationError);

    public static PendingSpecItem Rehydrate(
        string id,
        string componentId,
        int sortIndex,
        string topic,
        string? subtype,
        SpecContentMode contentMode,
        string? rawDataJson,
        string? bodyFile,
        string? notes,
        string? refKey,
        int stageIndex,
        string? validationErrorCode,
        string? validationError) =>
        new(
            id,
            componentId,
            Math.Max(1, sortIndex),
            topic,
            subtype,
            contentMode,
            rawDataJson,
            bodyFile,
            notes,
            refKey,
            stageIndex,
            validationErrorCode,
            validationError);

    public void SetSortIndex(int sortIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sortIndex);
        SortIndex = sortIndex;
    }

    public void ReassignComponent(string componentId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(componentId);
        ComponentId = componentId.Trim();
    }

    public void UpdateMetadata(string? subtype, bool hasSubtype, string? notes, bool hasNotes)
    {
        if (hasSubtype)
            Subtype = string.IsNullOrWhiteSpace(subtype) ? null : subtype.Trim();
        if (hasNotes)
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
    }

    public void SetContent(
        SpecContentMode contentMode,
        string? rawDataJson,
        string? bodyFile,
        string? validationErrorCode,
        string? validationError)
    {
        ContentMode = contentMode;
        RawDataJson = string.IsNullOrWhiteSpace(rawDataJson) ? null : rawDataJson;
        BodyFile = string.IsNullOrWhiteSpace(bodyFile) ? null : bodyFile.Trim();
        ValidationErrorCode = string.IsNullOrWhiteSpace(validationErrorCode) ? null : validationErrorCode.Trim();
        ValidationError = string.IsNullOrWhiteSpace(validationError) ? null : validationError.Trim();
    }

    public Result SetRefKey(string? refKey)
    {
        var res = RefKeyValidator.ValidateAndNormalize(refKey);
        if (!res.IsSuccess) return res.Error!;
        RefKey = res.Value;
        return Result.Success();
    }
}
