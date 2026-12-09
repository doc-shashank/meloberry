using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.Layouts;

public static class LayoutErrors
{
    public static Error InvalidTargetType(string targetType) => new("Layout.InvalidTargetType", $"Invalid layout target type '{targetType}'. Supported targets: {string.Join(", ", LayoutBoundsCatalog.AllValidTargets)}.", ErrorType.Validation);
    public static Error UnknownProperty(string targetType, string property) => new("Layout.UnknownProperty", $"Layout property '{property}' is not valid for target '{targetType}'.", ErrorType.Validation);
    public static Error OutOfBounds(string property, string value, string allowedBounds) => new("Layout.OutOfBounds", $"Value '{value}' for layout property '{property}' is out of bounds. Allowed: {allowedBounds}.", ErrorType.Validation);
    public static Error EntityGlobalPropertyNotAllowed(string property) => new(
        "Layout.GlobalPropertyOnEntity",
        $"Layout property '{property}' is deck-global and cannot be set as a per-component or per-question layoutOverride.",
        ErrorType.Validation,
        Hint: $"Configure '{property}' globally in layout settings for 'article', 'mcq', or 'flashcard'.");
}
