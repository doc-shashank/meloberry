using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Application.Orchestration;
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
        "pdf <status|install|uninstall|index|extract|text|unpack|render|outline|ocr|latex|ls|get|add|patch|rm|check|masks|apply-spec|batch-apply|unpack-draft|resolve-citation|model|config|cache> [args...] [--workspace dir] [--json]";

    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "skip-model", "force", "keep-model", "include-caption", "no-include-caption", "include-captions",
        "obfuscate-labels", "ignore-saved-masks",
        "emit-boxes-yaml", "emit-boxes-json", "no-signal", "no-figures", "headings-only",
        "coords", "no-coords", "tight-label-masks", "no-tight-label-masks",
        "split-panels", "no-split-panels", "preserve-vectors", "no-preserve-vectors", "refresh",
        "overlay", "include-projects", "tight-bounds", "no-tight-bounds", "offline", "no-offline",
        "auto-install", "no-auto-install", "extract-contour", "no-extract-contour",
        "include-metadata", "no-include-metadata",
        "emit-manifest", "no-emit-manifest",
        "prefer-polygon-masks", "no-prefer-polygon-masks",
        "exclude-headers-footers", "no-exclude-headers-footers",
        "de-hyphenate", "no-de-hyphenate",
        "normalize-ligatures", "no-normalize-ligatures",
        "all", "save-masks", "no-fallback",
        "prefer-image", "no-text", "no-tables", "no-equations"
    };

    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "workspace", "confidence", "iou", "out-subdir", "assets-subdir", "provider",
        "format", "for", "pages", "page", "pattern", "out",
        "table-format", "mask-padding", "padding", "split-level", "folder-threshold", "asset-layout", "heading",
        "dpi", "quality", "dir", "view", "category", "min-conf",
        "box", "rect", "poly", "number", "label", "caption", "title", "index", "move",
        "style", "color", "match", "mask-style", "mask-color", "mask-mode",
        "text-format", "limit",
        "topic", "comp", "spec", "latex", "article-comp", "quiz-comp",
        "sections", "doc", "source-path", "figure", "region"
    };

    private static readonly IReadOnlyDictionary<string, SubcommandHelp> SubcommandDocs =
        new Dictionary<string, SubcommandHelp>(StringComparer.OrdinalIgnoreCase)
        {
            ["status"] = new("pdf status", "Checks PDFium engine, ONNX runtime, active model, and cache status.", Examples: ["mby pdf status --json"]),
            ["install"] = new("pdf install [--provider directml|cpu] [--skip-model] [--force]", "Downloads pinned ONNX runtime and DocLayout-YOLO weights.", OptionsHelp: ["--provider <directml|cpu>", "--skip-model", "--force"]),
            ["uninstall"] = new("pdf uninstall [--keep-model]", "Removes downloaded ONNX runtime (and model unless --keep-model).", OptionsHelp: ["--keep-model"]),
            ["index"] = new("pdf index <pdfPath> [--workspace dir] [--confidence 0..1] [--refresh]", "Indexes a PDF's pages and figures into the cache.", OptionsHelp: ["--workspace <dir>", "--confidence <0..1>", "--refresh"]),
            ["extract"] = new(
                "pdf extract <pdfPath|docId> [selectors...] [--workspace dir] [--out-subdir assets] [--format png|jpg] [--obfuscate-labels] [--emit-boxes-json|--emit-boxes-yaml] [--for relabel|diagram-explore]",
                "Crops figures/tables from a PDF into workspace assets with optional label masking and normalized box emission.",
                OptionsHelp:
                [
                    "--workspace <dir>", "--out-subdir <subdir>", "--format <png|jpg>", "--dpi <72..600>", "--padding <0..100>",
                    "--include-caption", "--obfuscate-labels", "--ignore-saved-masks", "--style <solid|blur|pixelate|whiteout>",
                    "--color <#RRGGBB>", "--emit-boxes-json", "--emit-boxes-yaml", "--for <relabel|diagram-explore>",
                    "--table-format <image|markdown|both>", "--coords", "--tight-label-masks", "--mask-padding <0..64>",
                    "--split-panels", "--preserve-vectors", "--offline", "--no-signal"
                ],
                Examples: ["mby pdf extract ./chapter1.pdf \"Figure 1.2\" --workspace . --obfuscate-labels --emit-boxes-json --json"]),
            ["text"] = new(
                "pdf text <pdfPath|docId> [--pages 1-5|all] [--format markdown|json] [--headings-only] [--heading query] [--include-captions] [-o file]",
                "Extracts cleaned Markdown, structured blocks, or heading outlines from a PDF.",
                OptionsHelp: ["--pages <range|all>", "--format <markdown|json>", "--headings-only", "--heading <query>", "--include-captions", "-o, --out <file>"]),
            ["unpack"] = new(
                "pdf unpack <pdfPath> [--workspace dir] [--pattern sections|pages|single] [--pages range] [--no-figures] [--obfuscate-labels]",
                "Single-pass unpack of a textbook PDF into organized section Markdown and extracted figures.",
                OptionsHelp:
                [
                    "--workspace <dir>", "--pattern <sections|pages|single>", "--pages <range|all>", "--heading <query>",
                    "--split-level <1..6>", "--folder-threshold <1..6>", "--asset-layout <assigned|bulk>",
                    "--out-subdir <dir>", "--assets-subdir <dir>", "--no-figures", "--include-captions", "--obfuscate-labels",
                    "--table-format <image|markdown|both>", "--coords", "--tight-label-masks", "--mask-padding <0..64>",
                    "--split-panels", "--preserve-vectors", "--no-signal"
                ]),
            ["render"] = new(
                "pdf render <pdfPath|docId> [--pages 1-3|all] [--dpi 150] [--format png|jpg] [--overlay] [-o dir]",
                "Renders PDF pages to PNG/JPG with optional detected bounding-box QA overlays.",
                OptionsHelp: ["--pages <range|all>", "--dpi <72..600>", "--format <png|jpg>", "--overlay", "-o, --out <dir>"]),
            ["outline"] = new(
                "pdf outline <docId|pdfPath> [--no-fallback]",
                "Extracts hierarchical bookmark/heading outline with per-section figure, table, and equation counts.",
                OptionsHelp: ["--no-fallback  Return only native PDF bookmarks without heading-based fallback."]),
            ["ocr"] = new(
                "pdf ocr <figureId> [--save-masks] [--dpi 200] [--style solid|blur|pixelate|whiteout] [--color #RRGGBB]",
                "Runs local Windows OCR on an indexed figure region and optionally persists detected words as label masks.",
                OptionsHelp: ["--save-masks", "--dpi <100..360>", "--style <mode>", "--color <#RRGGBB>"]),
            ["latex"] = new(
                "pdf latex <figureId|docId> [--page n] [--box x,y,w,h]",
                "Reconstructs KaTeX-ready LaTeX from an indexed formula figure or explicit page region.",
                OptionsHelp: ["--page <n>", "--box <x,y,w,h>  Region in PDF points (required when passing a docId)."]),
            ["ls"] = new("pdf ls [--dir path] [--limit 25] [--all]", "Lists indexed PDF documents in the cache.", OptionsHelp: ["--dir <path>", "--limit <n>", "--all"]),
            ["get"] = new("pdf get <docId|figureId> [--view outline|full|ids] [--page n] [--category cat] [--min-conf 0..1]", "Inspects an indexed PDF document or single figure.", OptionsHelp: ["--view <outline|full|ids>", "--page <n>", "--category <cat>", "--min-conf <0..1>"]),
            ["add"] = new("pdf add <docId> --page <n> --box <x,y,w,h> [--category cat] [--number num] [--label text] [--caption text] [--index n]", "Manually adds a figure region to an indexed PDF."),
            ["patch"] = new("pdf patch <docId|figureId> [--box x,y,w,h] [--category cat] [--number num] [--label text] [--caption text] [--title text] [--move n]", "Patches figure bounds/metadata or document title."),
            ["rm"] = new("pdf rm <docId|figureId>", "Removes a figure or indexed document from the PDF index."),
            ["check"] = new("pdf check <docId>", "Runs integrity checks on an indexed PDF document (exits 2 on errors)."),
            ["masks"] = new(
                "pdf masks <figureId> [auto|list|add|rm|clear] [options]",
                "Inspects or edits rectangle/polygon label obfuscation masks on a figure.",
                OptionsHelp: ["--rect <x,y,w,h>", "--poly <x1,y1;x2,y2;...>", "--label <text>", "--style <mode>", "--color <#RRGGBB>", "--match <pattern>", "--index <n>"]),
            ["apply-spec"] = new(
                "pdf apply-spec <figureId|docId> [--topic image|relabel|diagram-explore|table|equation] [--workspace dir] [--comp id] [--spec id] [--latex str] [--prefer-image]",
                "Extracts a PDF figure/table/equation with spec-aware preset mapping and optionally writes it directly into a draft spec.",
                OptionsHelp: ["--topic <spec>", "--workspace <dir>", "--comp <compId>", "--spec <specId>", "--out-subdir <dir>", "--format <png|jpg>", "--dpi <n>", "--latex <str>", "--prefer-image"]),
            ["batch-apply"] = new(
                "pdf batch-apply <items.json|-> [--workspace dir] [--article-comp id] [--quiz-comp id] [--format png|jpg] [--dpi n]",
                "Atomically extracts and appends multiple queued PDF figures/tables/equations into the active workspace draft.",
                OptionsHelp: ["--workspace <dir>", "--article-comp <id>", "--quiz-comp <id>", "--format <png|jpg>", "--dpi <n>"]),
            ["unpack-draft"] = new(
                "pdf unpack-draft <docId|pdfPath> [--workspace dir] [--sections file|-] [--no-text] [--no-figures] [--no-tables] [--no-equations] [--format png|jpg] [--dpi n]",
                "Unpacks chapters/sections of a PDF directly into Article components and cited specs in the active draft.",
                OptionsHelp: ["--workspace <dir>", "--sections <file|->", "--no-text", "--no-figures", "--no-tables", "--no-equations", "--format <png|jpg>", "--dpi <n>"]),
            ["resolve-citation"] = new(
                "pdf resolve-citation --page <n> [--doc id] [--source-path path] [--figure id] [--region x,y,w,h]",
                "Resolves study card sourceCitation metadata back to an indexed PDF document, page, and normalized region.",
                OptionsHelp: ["--page <n> (required)", "--doc <docId>", "--source-path <path>", "--figure <figId>", "--region <x,y,w,h>"]),
            ["model"] = new("pdf model <info|set|threshold|reset> [args...]", "Inspects or configures the ONNX layout detection model and thresholds."),
            ["config"] = new("pdf config <get|set|reset> [flags/options]", "Reads, updates, or resets persistent PDF extraction defaults."),
            ["cache"] = new("pdf cache <status|clear> [--include-projects]", "Inspects or clears the disposable PDF document cache.")
        };

    public PdfCliCommand()
        : base(new CommandDescriptor(
            Verb: "pdf",
            Usage: UsageText,
            Description: "Integrated native PDF intelligence engine for text, figures, outlines, OCR, KaTeX equations, page rendering, surgical box/mask editing, draft bridging, and ONNX runtime/model management.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            AllowedValueOptions: AllowedValues,
            Prerequisites: "Built-in PDFium engine is always available. Run 'mby pdf install' once to download the optional ONNX runtime and DocLayout-YOLO weights.",
            OptionsHelp:
            [
                "--workspace <dir>         Target workspace directory (defaults to CWD).",
                "--confidence <0..1>       Detection confidence threshold override.",
                "--iou <0..1>              NMS IoU threshold override (for 'pdf model').",
                "--pattern <mode>          Unpack arrangement for 'pdf unpack': 'sections' (default), 'pages', or 'single'.",
                "--pages <range|all>       Page filter for 'pdf text', 'pdf unpack', or 'pdf render' (e.g. '1-5', '2,4-6', or 'all').",
                "--page <n>                Single 1-based page number (for 'pdf add', 'pdf get', 'pdf latex', 'pdf resolve-citation').",
                "--dpi <72..600>           Render/extraction/OCR DPI.",
                "--overlay                 Draw detected bounding-box QA overlay on rendered pages.",
                "--box <x,y,w,h>           Figure or equation bounding box in PDF points.",
                "--rect <x,y,w,h>          Mask rectangle in PDF points (for 'pdf masks <figId> add').",
                "--poly <x1,y1;x2,y2;...>  Mask polygon vertices in PDF points (for 'pdf masks <figId> add').",
                "--region <x,y,w,h>        Normalized [0..1] citation region for 'pdf resolve-citation'.",
                "--category <cat>          Figure category: figure|diagram|chart|table|formula|box|algorithm|region.",
                "--number <num>            Figure number (e.g. '1.2').",
                "--label / --caption / --title <text>  Figure/mask/document text fields.",
                "--view <outline|full|ids> Output detail level for 'pdf get'.",
                "--limit <n> / --all       Pagination controls for 'pdf ls'.",
                "--style <mode>            Mask obfuscation style: solid|blur|pixelate|whiteout.",
                "--color <#RRGGBB>         Mask solid fill hex color.",
                "--index <n> / --move <n>  1-based figure/mask position indices.",
                "--provider <directml|cpu> ONNX execution provider for 'pdf install' / 'pdf config set'.",
                "--skip-model / --force / --keep-model  Runtime install/uninstall toggles.",
                "--save-masks              Persist OCR detections as label masks on 'pdf ocr'.",
                "--no-fallback             Disable heading fallback on 'pdf outline'.",
                "--topic / --comp / --spec Spec targeting for 'pdf apply-spec'.",
                "--article-comp / --quiz-comp  Default component IDs for 'pdf batch-apply'.",
                "--sections <file|->       JSON section list for 'pdf unpack-draft'.",
                "--no-text / --no-figures / --no-tables / --no-equations  Content filters for 'pdf unpack-draft' / 'pdf unpack'.",
                "--doc / --source-path / --figure  Citation selectors for 'pdf resolve-citation'.",
                "--out-subdir / --assets-subdir / -o, --out <path>  Output paths.",
                "--headings-only / --heading <query> / --include-captions  Text extraction controls.",
                "--format <fmt> / --text-format <fmt> / --table-format <mode>  Output format selectors.",
                "--include-caption / --obfuscate-labels / --ignore-saved-masks / --padding <0..100>",
                "--emit-boxes-json / --emit-boxes-yaml / --for <relabel|diagram-explore>",
                "--coords / --tight-label-masks / --mask-padding <px> / --split-panels / --preserve-vectors",
                "--offline / --auto-install / --extract-contour / --include-metadata / --emit-manifest / --prefer-polygon-masks / --exclude-headers-footers / --de-hyphenate / --normalize-ligatures (each supports --no-* in 'config set')",
                "--split-level <1..6> / --folder-threshold <1..6> / --asset-layout <assigned|bulk>",
                "--refresh / --include-projects / --no-signal"
            ],
            Examples:
            [
                "mby pdf status --json",
                "mby pdf unpack ./chapter1.pdf --workspace . --pattern sections --json",
                "mby pdf outline <docId> --json",
                "mby pdf ocr <figureId> --save-masks --json",
                "mby pdf latex <figureId> --json",
                "mby pdf apply-spec <figureId> --topic relabel --workspace . --comp q1 --spec s1 --json",
                "mby pdf extract ./chapter1.pdf \"Figure 1.2\" --workspace . --obfuscate-labels --emit-boxes-json --json",
                "mby pdf masks <figureId> add --rect 120,140,80,18 --label \"Atrium\" --json"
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
        AddManualFigureHandler addManualFigureHandler,
        PatchTargetHandler patchTargetHandler,
        DeleteTargetHandler deleteTargetHandler,
        LintDocumentHandler lintDocumentHandler,
        ListFigureMasksHandler listFigureMasksHandler,
        AddFigureMaskHandler addFigureMaskHandler,
        RemoveFigureMaskHandler removeFigureMaskHandler,
        ClearFigureMasksHandler clearFigureMasksHandler,
        AutoMaskFigureLabelsHandler autoMaskFigureLabelsHandler,
        GetModelInfoHandler getModelInfoHandler,
        SetModelHandler setModelHandler,
        SetModelThresholdHandler setModelThresholdHandler,
        ResetModelHandler resetModelHandler,
        GetPdfDefaultsHandler getPdfDefaultsHandler,
        UpdatePdfDefaultsHandler updatePdfDefaultsHandler,
        ResetPdfDefaultsHandler resetPdfDefaultsHandler,
        GetCacheStatusHandler getCacheStatusHandler,
        ClearCacheHandler clearCacheHandler,
        ApplyPdfToSpecHandler applyPdfToSpecHandler,
        BatchApplyPdfItemsHandler batchApplyPdfItemsHandler,
        UnpackPdfToDraftHandler unpackPdfToDraftHandler,
        ResolvePdfCitationTargetHandler resolvePdfCitationTargetHandler) : ICommandHandler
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
                "status" => await HandleStatusAsync(context),
                "install" => await HandleInstallAsync(context),
                "uninstall" => await HandleUninstallAsync(context),
                "index" => await HandleIndexAsync(context),
                "extract" => await HandleExtractAsync(context),
                "masks" => await HandleMasksAsync(context),
                "text" => await HandleTextAsync(context),
                "unpack" => await HandleUnpackAsync(context),
                "render" => await HandleRenderAsync(context),
                "outline" => await HandleOutlineAsync(context),
                "ocr" => await HandleOcrAsync(context),
                "latex" => await HandleLatexAsync(context),
                "ls" or "list" => await HandleListDocsAsync(context),
                "get" => await HandleGetTargetAsync(context),
                "add" => await HandleAddFigureAsync(context),
                "patch" => await HandlePatchTargetAsync(context),
                "rm" or "delete" => await HandleRemoveTargetAsync(context),
                "check" or "lint" => await HandleCheckDocumentAsync(context),
                "apply-spec" => await HandleApplySpecAsync(context),
                "batch-apply" => await HandleBatchApplyAsync(context),
                "unpack-draft" => await HandleUnpackDraftAsync(context),
                "resolve-citation" => await HandleResolveCitationAsync(context),
                "model" => await HandleModelAsync(context),
                "config" => await HandleConfigAsync(context),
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
