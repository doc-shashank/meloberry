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
                "pdf runtime <status|install> [options]",
                "Checks or installs optional figure-detection models and runtime.",
                Examples: ["mby pdf runtime status --json", "mby pdf runtime install --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["runtime status"] = new(
                "pdf runtime status",
                "Checks built-in PDF engine, optional figure-detection runtime/model, and cache status.",
                Examples: ["mby pdf runtime status --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["runtime install"] = new(
                "pdf runtime install [--provider directml|cpu] [--skip-model] [--force]",
                "Installs optional figure-detection runtime and models.",
                OptionsHelp: ["--provider <directml|cpu>", "--skip-model", "--force"],
                Examples: ["mby pdf runtime install --provider directml --json"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "skip-model", "force" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "provider" }),
            ["extract"] = new(
                "pdf extract <pdfPath|docId> [selectors...] [--workspace dir] [--out-subdir assets] [--format png|jpg] [--include-caption] [--obfuscate-labels] [--emit-boxes-json] [--for relabel|diagram-explore] [--offline]",
                "Crops figures/tables from a PDF into workspace assets with optional label masking and normalized JSON box emission.",
                OptionsHelp:
                [
                    "--workspace <dir>", "--out-subdir <subdir>", "--format <png|jpg>", "--dpi <72..600>", "--padding <0..100>",
                    "--confidence <0..1>", "--include-caption", "--obfuscate-labels", "--ignore-saved-masks",
                    "--mask-style <solid|blur|pixelate|whiteout>", "--mask-color <#RRGGBB>",
                    "--emit-boxes-json", "--for <relabel|diagram-explore>",
                    "--table-format <image|markdown|both>", "--coords", "--tight-label-masks", "--mask-padding <0..20>",
                    "--split-panels", "--preserve-vectors", "--offline"
                ],
                Examples: ["mby pdf extract ./chapter1.pdf \"Figure 1.2\" --workspace . --emit-boxes-json --for relabel --json"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "include-caption", "obfuscate-labels", "ignore-saved-masks",
                    "emit-boxes-json", "coords", "tight-label-masks",
                    "split-panels", "preserve-vectors", "offline"
                },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "workspace", "out-subdir", "format", "for", "confidence", "dpi", "padding",
                    "mask-padding", "table-format", "mask-style", "mask-color"
                }),
            ["text"] = new(
                "pdf text <pdfPath|docId> [--workspace dir] [--pages 1-5|all] [--format markdown|json] [--heading query] [--include-captions] [--offline] [-o file]",
                "Extracts cleaned Markdown or structured text blocks from a PDF (use 'mby pdf outline --source headings' for heading outlines).",
                OptionsHelp: ["--workspace <dir>", "--pages <range|all>", "--format <markdown|json>", "--heading <query>", "--include-captions", "--offline", "-o, --out <file>"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "include-captions", "offline" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace", "pages", "format", "heading", "out" }),
            ["unpack"] = new(
                "pdf unpack <pdfPath> [--workspace dir] [--pattern sections|pages|single] [--pages range] [--no-figures] [--obfuscate-labels] [--offline]",
                "Single-pass unpack of a textbook PDF into organized section Markdown and extracted figures.",
                OptionsHelp:
                [
                    "--workspace <dir>", "--pattern <sections|pages|single>", "--pages <range|all>", "--heading <query>",
                    "--split-level <1..4>", "--folder-threshold <1..4>", "--asset-layout <assigned|bulk>",
                    "--out-subdir <dir>", "--assets-subdir <dir>", "--format <png|jpg>", "--confidence <0.05..0.99>",
                    "--no-figures", "--include-captions", "--obfuscate-labels", "--offline",
                    "--table-format <image|markdown|both>", "--coords", "--tight-label-masks", "--mask-padding <0..20>",
                    "--split-panels", "--preserve-vectors"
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
            ["render"] = new(
                "pdf render <pdfPath|docId> [--workspace dir] [--pages 1-3|all] [--dpi 150] [--format png|jpg] [--overlay] [--offline] [-o dir]",
                "Renders PDF pages to PNG/JPG with optional detected bounding-box QA overlays.",
                OptionsHelp: ["--workspace <dir>", "--pages <range|all>", "--dpi <72..600>", "--format <png|jpg>", "--overlay", "--offline", "-o, --out <dir>"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "overlay", "offline" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace", "pages", "dpi", "format", "out" }),
            ["outline"] = new(
                "pdf outline <docId|pdfPath> [--workspace dir] [--source auto|bookmarks|headings] [--pages range|all] [--offline] [-o file]",
                "Extracts hierarchical bookmark/heading outline with per-section figure, table, and equation counts.",
                OptionsHelp:
                [
                    "--workspace <dir>",
                    "--source <auto|bookmarks|headings>  Outline source (default 'auto': native bookmarks with heading fallback).",
                    "--pages <range|all>                 Filter outline nodes to matching page range (e.g. '1-10').",
                    "--offline                           Skip automatic figure-detection runtime/model downloads (outline already avoids auto-downloading on unindexed PDFs).",
                    "-o, --out <file>                    Write outline to Markdown (or .json) file."
                ],
                Examples:
                [
                    "mby pdf outline ./chapter1.pdf --json",
                    "mby pdf outline ./chapter1.pdf --source headings --pages 1-20 -o ./toc.md --json"
                ],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "offline" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace", "source", "pages", "out" })
        };

    public PdfCliCommand()
        : base(new CommandDescriptor(
            Verb: "pdf",
            Usage: UsageText,
            Description: "Integrated PDF extraction engine for unpacking, outlines, text, figure extraction, page rendering, and runtime management (use Meloberry Studio for interactive masks/OCR/LaTeX).",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: CommandDescriptor.UnionFlags(SubcommandDocs),
            AllowedValueOptions: CommandDescriptor.UnionValues(SubcommandDocs),
            Prerequisites: "Built-in PDF engine is always available. Run 'mby pdf runtime install' once to install optional figure-detection models.",
            Examples:
            [
                "mby pdf runtime status --json",
                "mby pdf unpack ./chapter1.pdf --workspace . --pattern sections --json",
                "mby pdf outline ./chapter1.pdf --source auto --json",
                "mby pdf text ./chapter1.pdf --pages 1-5 --json",
                "mby pdf extract ./chapter1.pdf \"Figure 1.2\" --workspace . --emit-boxes-json --for relabel --json",
                "mby pdf render ./chapter1.pdf --pages 1-2 --dpi 150 --json"
            ],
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
