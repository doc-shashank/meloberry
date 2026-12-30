using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Application.Pdf.Analysis;
using Meloberry.Application.Pdf.Configuration;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Application.Pdf.Extraction;
using Meloberry.Application.Pdf.Models;
using Meloberry.Cli.Abstractions;

namespace Meloberry.Cli.Commands;

public sealed partial class PdfCliCommand : CliCommand
{
    private const string UsageText =
        "pdf <runtime|unpack|outline|text|extract|render> [args...] [options]";

    private static readonly HashSet<string> EmptySet = new(StringComparer.OrdinalIgnoreCase);

    private static readonly IReadOnlyDictionary<string, SubcommandHelp> SubcommandDocs =
        new Dictionary<string, SubcommandHelp>(StringComparer.OrdinalIgnoreCase)
        {
            ["runtime"] = new(
                Usage: "pdf runtime <status|install> [options]",
                Summary: "Check or install optional figure-detection models.",
                Description: "Checks readiness of or installs the optional figure-detection models used for automatic PDF figure extraction.",
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet,
                ShowInParentList: false),
            ["runtime status"] = new(
                Usage: "pdf runtime status",
                Summary: "Check PDF extraction readiness and installed figure-detection models.",
                Description: "Reports whether PDF text/rendering and optional figure-detection models are installed and ready.\nReturns availability flags, active provider, and model details.",
                Examples: ["mby pdf runtime status --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["runtime install"] = new(
                Usage: "pdf runtime install [--provider directml|cpu] [--skip-model] [--force]",
                Summary: "Install optional figure-detection runtime and models.",
                Description: "Downloads and installs the optional figure-detection runtime and models for automatic PDF figure cropping.\nReturns the installed provider, model paths, and readiness status.",
                Options:
                [
                    new("--provider <directml|cpu>", "Execution backend to install: 'directml' (GPU) or 'cpu'."),
                    new("--skip-model", "Install only the runtime without downloading detection model weights."),
                    new("--force", "Reinstall even if the runtime and models are already present.")
                ],
                Examples: ["mby pdf runtime install --provider directml --json"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "skip-model", "force" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "provider" }),
            ["unpack"] = new(
                Usage: "pdf unpack <pdfPath> [options]",
                Summary: "Unpack a PDF into section Markdown files and extracted figure images.",
                Description: "Extracts structured Markdown files and detected figure/table images from a PDF in one pass.\nReturns a manifest listing generated Markdown paths, asset paths, and section counts.",
                Options:
                [
                    new("--workspace <dir>", "Destination workspace directory (defaults to current directory)."),
                    new("--pattern <sections|pages|single>", "Output split strategy: by heading sections, per page, or one combined file."),
                    new("--pages <range|all>", "Page range to unpack (e.g. '1-10', '3,5-8', or 'all')."),
                    new("--heading <query>", "Restrict unpacking to sections matching a heading substring."),
                    new("--split-level <1..4>", "Maximum heading depth used to split section files (default 2)."),
                    new("--folder-threshold <1..4>", "Heading depth above which sections are grouped into subfolders."),
                    new("--asset-layout <assigned|bulk>", "Place images next to each section ('assigned') or in one shared folder ('bulk')."),
                    new("--out-subdir <dir>", "Subdirectory inside workspace for generated Markdown files."),
                    new("--assets-subdir <dir>", "Subdirectory inside workspace for extracted image files."),
                    new("--format <png|jpg>", "Output image format for extracted figures (default 'png')."),
                    new("--confidence <0.05..0.99>", "Minimum detection confidence score for figures and tables."),
                    new("--no-figures", "Skip figure extraction and emit Markdown text only."),
                    new("--include-captions", "Keep figure caption areas inside cropped images."),
                    new("--obfuscate-labels", "Mask detected text labels inside extracted figures."),
                    new("--table-format <image|markdown|both>", "Export detected tables as images, Markdown tables, or both."),
                    new("--coords", "Include normalized bounding-box coordinates in the manifest."),
                    new("--tight-label-masks", "Shrink label masks tightly around detected label text."),
                    new("--mask-padding <0..20>", "Extra padding in pixels around each label mask."),
                    new("--no-ocr", "Disable automatic local OCR fallback when a figure has no vector PDF text labels."),
                    new("--force-ocr", "Force local OCR label detection instead of vector PDF text extraction."),
                    new("--split-panels", "Split multi-panel figures into separate panel images."),
                    new("--preserve-vectors", "Export vector-only graphics as SVG when possible."),
                    new("--offline", "Fail instead of downloading missing figure-detection models.")
                ],
                Examples:
                [
                    "mby pdf unpack ./chapter1.pdf --workspace . --pattern sections --json",
                    "mby pdf unpack ./chapter1.pdf --pages 1-15 --no-figures --json"
                ],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "no-figures", "include-captions", "obfuscate-labels", "coords",
                    "tight-label-masks", "split-panels", "preserve-vectors", "offline"
                },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "workspace", "pattern", "pages", "heading", "split-level", "folder-threshold",
                    "asset-layout", "out-subdir", "assets-subdir", "format", "confidence", "table-format", "mask-padding"
                }),
            ["outline"] = new(
                Usage: "pdf outline <pdfPath|docId> [options]",
                Summary: "Extract a hierarchical bookmark or heading outline with item counts.",
                Description: "Extracts the document table of contents from native PDF bookmarks or detected headings, with per-section page ranges and figure/table counts.\nWrites to stdout or a file when -o is provided.",
                Options:
                [
                    new("--workspace <dir>", "Workspace directory used to resolve relative PDF paths."),
                    new("--source <auto|bookmarks|headings>", "Outline source (default 'auto': native bookmarks with heading fallback)."),
                    new("--pages <range|all>", "Filter outline entries to a page range (e.g. '1-20' or 'all')."),
                    new("--offline", "Skip automatic figure-detection model downloads."),
                    new("-o, --out <file>", "Write the outline to a Markdown or .json file.")
                ],
                Examples:
                [
                    "mby pdf outline ./chapter1.pdf --json",
                    "mby pdf outline ./chapter1.pdf --source headings --pages 1-20 -o ./toc.md --json"
                ],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "offline" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace", "source", "pages", "out" }),
            ["text"] = new(
                Usage: "pdf text <pdfPath|docId> [options]",
                Summary: "Extract cleaned Markdown or structured JSON text from a PDF.",
                Description: "Extracts readable Markdown or structured text blocks from selected pages or headings of a PDF.\nWrites to stdout or a file when -o is provided.",
                Options:
                [
                    new("--workspace <dir>", "Workspace directory used to resolve relative PDF paths."),
                    new("--pages <range|all>", "Page range to extract (e.g. '1-5' or 'all')."),
                    new("--format <markdown|json>", "Output text format: 'markdown' (default) or 'json'."),
                    new("--heading <query>", "Extract only sections matching a heading substring."),
                    new("--include-captions", "Include figure and table captions in extracted text."),
                    new("--offline", "Skip automatic figure-detection model downloads."),
                    new("-o, --out <file>", "Write extracted text to the specified output file.")
                ],
                Examples:
                [
                    "mby pdf text ./chapter1.pdf --pages 1-5 --json",
                    "mby pdf text ./chapter1.pdf --heading \"Cardiac Cycle\" -o ./notes.md --json"
                ],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "include-captions", "offline" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace", "pages", "format", "heading", "out" }),
            ["extract"] = new(
                Usage: "pdf extract <pdfPath|docId> [selectors...] [options]",
                Summary: "Crop specific figures or tables from a PDF into workspace images.",
                Description: "Crops matching figures or tables (by caption selector, page, or all) into workspace image files, with optional label masking and box JSON metadata.\nReturns extracted image paths, captions, and optional mask/hotspot JSON paths.",
                Options:
                [
                    new("--workspace <dir>", "Destination workspace directory (defaults to current directory)."),
                    new("--out-subdir <subdir>", "Subdirectory inside workspace for extracted images."),
                    new("--format <png|jpg>", "Output image format (default 'png')."),
                    new("--dpi <72..600>", "Render resolution in DPI for cropped figures."),
                    new("--padding <0..100>", "Extra crop margin in pixels around each figure."),
                    new("--confidence <0..1>", "Minimum detection confidence threshold (0..1)."),
                    new("--include-caption", "Include the figure caption region inside the cropped image."),
                    new("--obfuscate-labels", "Mask detected text labels directly on the exported image."),
                    new("--ignore-saved-masks", "Ignore previously saved label masks and re-detect fresh masks."),
                    new("--mask-style <solid|blur|pixelate|whiteout>", "Visual style used when --obfuscate-labels is enabled."),
                    new("--mask-color <#RRGGBB>", "Hex fill color used when --mask-style is 'solid'."),
                    new("--emit-boxes-json", "Write a sidecar .meta.json file with normalized label/region boxes."),
                    new("--for <relabel|diagram-explore>", "Format sidecar box metadata for 'relabel' or 'diagram-explore' specs."),
                    new("--table-format <image|markdown|both>", "Export matched tables as images, Markdown, or both."),
                    new("--coords", "Include normalized bounding-box coordinates in JSON output."),
                    new("--tight-label-masks", "Shrink label masks tightly around detected label text."),
                    new("--mask-padding <0..20>", "Extra padding in pixels around each label mask."),
                    new("--no-ocr", "Disable automatic local OCR fallback when a figure has no vector PDF text labels."),
                    new("--force-ocr", "Force local OCR label detection instead of vector PDF text extraction."),
                    new("--split-panels", "Split multi-panel figures into separate panel images."),
                    new("--preserve-vectors", "Export vector-only graphics as SVG when possible."),
                    new("--offline", "Fail instead of downloading missing figure-detection models.")
                ],
                Examples:
                [
                    "mby pdf extract ./chapter1.pdf \"Figure 1.2\" --workspace . --emit-boxes-json --for relabel --json"
                ],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "include-caption", "obfuscate-labels", "ignore-saved-masks",
                    "emit-boxes-json", "coords", "tight-label-masks",
                    "no-ocr", "force-ocr",
                    "split-panels", "preserve-vectors", "offline"
                },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "workspace", "out-subdir", "format", "for", "confidence", "dpi", "padding",
                    "mask-padding", "table-format", "mask-style", "mask-color"
                }),
            ["render"] = new(
                Usage: "pdf render <pdfPath|docId> [options]",
                Summary: "Render PDF pages to PNG or JPG images with optional box overlays.",
                Description: "Renders selected PDF pages to PNG or JPG images for visual inspection, optionally drawing detected figure bounding boxes.\nReturns the list of rendered image file paths.",
                Options:
                [
                    new("--workspace <dir>", "Workspace directory used to resolve relative paths."),
                    new("--pages <range|all>", "Page range to render (e.g. '1-3' or 'all')."),
                    new("--dpi <72..600>", "Render resolution in DPI (default 150)."),
                    new("--format <png|jpg>", "Output image format (default 'png')."),
                    new("--overlay", "Draw detected figure and table bounding-box overlays on rendered pages."),
                    new("--offline", "Skip automatic figure-detection model downloads."),
                    new("-o, --out <dir>", "Destination directory for rendered page images.")
                ],
                Examples:
                [
                    "mby pdf render ./chapter1.pdf --pages 1-2 --dpi 150 --json"
                ],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "overlay", "offline" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace", "pages", "dpi", "format", "out" })
        };

    public PdfCliCommand()
        : base(new CommandDescriptor(
            Verb: "pdf",
            Usage: UsageText,
            Summary: "Extract text, outlines, figures, and rendered pages from PDFs.",
            Description: "Extracts section Markdown, outlines, figures, and rendered page images from textbook PDFs, and manages optional figure-detection models.\nText, outline, and page rendering work immediately; run 'mby pdf runtime install' once for automatic figure detection.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: CommandDescriptor.UnionFlags(SubcommandDocs),
            AllowedValueOptions: CommandDescriptor.UnionValues(SubcommandDocs),
            Subcommands: SubcommandDocs))
    {
    }

    public sealed partial class Handler(
        IPdfFigureExtractionPort pdfExtraction,
        IWorkingDirectoryProvider workingDirectoryProvider,
        ExtractPdfFiguresHandler extractFiguresHandler,
        UnpackPdfHandler unpackPdfHandler,
        RenderPagesHandler renderPagesHandler,
        IngestPdfHandler coreIngestPdfHandler,
        GetDocumentOutlineHandler getDocumentOutlineHandler,
        GetModelInfoHandler getModelInfoHandler,
        GetCacheStatusHandler getCacheStatusHandler,
        GetPdfDefaultsHandler getPdfDefaultsHandler) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 1)
            {
                return CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    $"Usage: {UsageText}",
                    context.GlobalOptions.Json);
            }

            var sub = context.PositionalArgs[0].Trim().ToLowerInvariant();
            return sub switch
            {
                "runtime" => await HandleRuntimeAsync(context),
                "extract" => await HandleExtractAsync(context),
                "text" => await HandleTextAsync(context),
                "unpack" => await HandleUnpackAsync(context),
                "render" => await HandleRenderAsync(context),
                "outline" => await HandleOutlineAsync(context),
                _ => CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    $"Unknown pdf subcommand '{sub}'. Run 'mby pdf --help' for supported subcommands.",
                    context.GlobalOptions.Json)
            };
        }
    }
}
