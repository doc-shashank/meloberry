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
        "pdf <runtime|unpack|outline|text|index|extract|render|ocr|latex|masks|ls|get|cache> [args...] [--workspace dir] [--json]";

    private static readonly HashSet<string> EmptySet = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ClearablePdfTextFields = new(StringComparer.OrdinalIgnoreCase) { "label" };

    private static readonly IReadOnlyDictionary<string, SubcommandHelp> SubcommandDocs =
        new Dictionary<string, SubcommandHelp>(StringComparer.OrdinalIgnoreCase)
        {
            ["runtime"] = new(
                "pdf runtime <status|install|uninstall> [options]",
                "Checks, installs, or uninstalls optional figure-detection models and runtime.",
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
            ["runtime uninstall"] = new(
                "pdf runtime uninstall [--keep-model]",
                "Removes optional figure-detection runtime (and models unless --keep-model).",
                OptionsHelp: ["--keep-model"],
                Examples: ["mby pdf runtime uninstall --keep-model --json"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "keep-model" },
                AllowedValueOptions: EmptySet),
            ["index"] = new(
                "pdf index <pdfPath> [--workspace dir] [--confidence 0..1] [--refresh] [--offline]",
                "Indexes a PDF's pages and figures into the cache.",
                OptionsHelp: ["--workspace <dir>", "--confidence <0..1>", "--refresh", "--offline"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "refresh", "offline" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace", "confidence" }),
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
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace", "source", "pages", "out" }),
            ["ocr"] = new(
                "pdf ocr <figureId> [--dpi 200]",
                "Runs local Windows OCR on an indexed figure region and returns recognized text/word boxes (use 'mby pdf masks auto --ocr' to persist OCR masks).",
                OptionsHelp: ["--dpi <100..360>  Render DPI for OCR (default 200)."],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "dpi" }),
            ["latex"] = new(
                "pdf latex <figureId|docId> [--page n] [--box x,y,w,h]",
                "Reconstructs KaTeX-ready LaTeX from an indexed formula figure or explicit page region (in PDF points).",
                OptionsHelp: ["--page <n>", "--box <x,y,w,h>  Region in PDF points (required when passing a docId)."],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "page", "box" }),
            ["ls"] = new(
                "pdf ls [--dir path] [--limit 25] [--all]",
                "Lists indexed PDF documents in the cache.",
                OptionsHelp: ["--dir <path>", "--limit <n>", "--all"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "all" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "dir", "limit" }),
            ["get"] = new(
                "pdf get <docId|figureId> [--view outline|full|ids] [--page n] [--category cat] [--min-conf 0..1]",
                "Inspects an indexed PDF document or single figure.",
                OptionsHelp: ["--view <outline|full|ids>", "--page <n>", "--category <cat>", "--min-conf <0..1>"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "view", "page", "category", "min-conf" }),
            ["masks"] = new(
                "pdf masks <auto|list|add|rm|clear> <figureId> [options]",
                "Inspects or edits rectangle/polygon label obfuscation masks (in PDF points) on a figure.",
                Examples:
                [
                    "mby pdf masks auto Fig_... --ocr --dpi 240 --json",
                    "mby pdf masks add Fig_... --box 120,140,80,18 --label \"Atrium\" --json",
                    "mby pdf masks list Fig_... --json"
                ],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["masks auto"] = new(
                "pdf masks auto <figureId> [--match text] [--ocr] [--dpi 200] [--mask-style solid|blur|pixelate|whiteout] [--mask-color #RRGGBB]",
                "Auto-detects text labels inside a figure (vector-first with OCR fallback, or forced bitmap OCR with --ocr) and persists them as masks.",
                OptionsHelp:
                [
                    "--match <text>                             Comma-separated case-insensitive substring filter(s) for detected labels.",
                    "--ocr                                      Force bitmap OCR instead of vector-first label detection.",
                    "--dpi <100..360>                           Bitmap render DPI when OCR runs (default 200).",
                    "--mask-style <solid|blur|pixelate|whiteout>",
                    "--mask-color <#RRGGBB>"
                ],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ocr" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "match", "dpi", "mask-style", "mask-color" }),
            ["masks list"] = new(
                "pdf masks list <figureId>",
                "Lists saved masks and detected labels for a figure.",
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["masks add"] = new(
                "pdf masks add <figureId> (--box <x,y,w,h> | --poly <x1,y1;x2,y2;...>) [--label text] [--mask-style mode] [--mask-color #RRGGBB]",
                "Adds a rectangle or polygon mask (in PDF points) to a figure.",
                OptionsHelp: ["--box <x,y,w,h> (in PDF points)", "--poly <x1,y1;...> (in PDF points)", "--label <text>", "--mask-style <mode>", "--mask-color <#RRGGBB>"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "box", "poly", "label", "mask-style", "mask-color" }),
            ["masks rm"] = new(
                "pdf masks rm <figureId> <index>",
                "Removes a 1-based mask from a figure.",
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["masks clear"] = new(
                "pdf masks clear <figureId>",
                "Clears all saved masks from a figure.",
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["cache"] = new(
                "pdf cache clear [--include-projects]",
                "Clears the disposable PDF document cache (use 'mby pdf runtime status' to inspect cache size).",
                Examples: ["mby pdf cache clear --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["cache clear"] = new(
                "pdf cache clear [--include-projects]",
                "Clears the disposable PDF document cache (and optionally project caches).",
                OptionsHelp: ["--include-projects  Also clear project-associated PDF index entries."],
                Examples: ["mby pdf cache clear --json"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "include-projects" },
                AllowedValueOptions: EmptySet)
        };

    public PdfCliCommand()
        : base(new CommandDescriptor(
            Verb: "pdf",
            Usage: UsageText,
            Description: "Integrated PDF extraction engine for text, figures, outlines, OCR, KaTeX equations, page rendering, label masking, and runtime management.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: CommandDescriptor.UnionFlags(SubcommandDocs),
            AllowedValueOptions: CommandDescriptor.UnionValues(SubcommandDocs),
            AllowEmptyValueOptions: ClearablePdfTextFields,
            Prerequisites: "Built-in PDF engine is always available. Run 'mby pdf runtime install' once to install optional figure-detection models.",
            Examples:
            [
                "mby pdf runtime status --json",
                "mby pdf unpack ./chapter1.pdf --workspace . --pattern sections --json",
                "mby pdf outline ./chapter1.pdf --source auto --json",
                "mby pdf ocr <figureId> --json",
                "mby pdf latex <figureId> --json",
                "mby pdf extract ./chapter1.pdf \"Figure 1.2\" --workspace . --emit-boxes-json --for relabel --json",
                "mby pdf masks auto <figureId> --ocr --dpi 240 --json",
                "mby pdf masks add <figureId> --box 120,140,80,18 --label \"Atrium\" --json"
            ],
            Subcommands: SubcommandDocs))
    {
    }

    public sealed partial class Handler(
        IPdfFigureExtractionPort pdfExtraction,
        IWorkingDirectoryProvider workingDirectoryProvider,
        IngestPdfWithCacheHandler ingestPdfHandler,
        ExtractPdfFiguresHandler extractFiguresHandler,
        UnpackPdfHandler unpackPdfHandler,
        UninstallRuntimeHandler uninstallRuntimeHandler,
        RenderPagesHandler renderPagesHandler,
        IngestPdfHandler coreIngestPdfHandler,
        ListDocumentsHandler listDocumentsHandler,
        GetTargetHandler getTargetHandler,
        GetDocumentOutlineHandler getDocumentOutlineHandler,
        RunFigureOcrHandler runFigureOcrHandler,
        ExtractEquationLatexHandler extractEquationLatexHandler,
        ListFigureMasksHandler listFigureMasksHandler,
        AddFigureMaskHandler addFigureMaskHandler,
        RemoveFigureMaskHandler removeFigureMaskHandler,
        ClearFigureMasksHandler clearFigureMasksHandler,
        AutoMaskFigureLabelsHandler autoMaskFigureLabelsHandler,
        GetModelInfoHandler getModelInfoHandler,
        GetCacheStatusHandler getCacheStatusHandler,
        ClearCacheHandler clearCacheHandler,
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
                "index" => await HandleIndexAsync(context),
                "extract" => await HandleExtractAsync(context),
                "masks" => await HandleMasksAsync(context),
                "text" => await HandleTextAsync(context),
                "unpack" => await HandleUnpackAsync(context),
                "render" => await HandleRenderAsync(context),
                "outline" => await HandleOutlineAsync(context),
                "ocr" => await HandleOcrAsync(context),
                "latex" => await HandleLatexAsync(context),
                "ls" => await HandleListDocsAsync(context),
                "get" => await HandleGetTargetAsync(context),
                "cache" => await HandleCacheAsync(context),
                _ => CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    $"Unknown pdf subcommand '{sub}'. Run 'mby pdf --help' for supported subcommands.",
                    context.GlobalOptions.Json)
            };
        }
    }
}
