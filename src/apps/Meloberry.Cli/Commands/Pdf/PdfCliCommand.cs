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
        "pdf <runtime|index|extract|text|unpack|render|outline|ocr|latex|ls|get|add|patch|rm|check|masks|apply-spec|batch-apply|unpack-draft|resolve-citation|model|config|cache> [args...] [--workspace dir] [--json]";

    private static readonly HashSet<string> EmptySet = new(StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "skip-model", "force", "keep-model", "include-caption", "no-include-caption", "include-captions",
        "obfuscate-labels", "ignore-saved-masks",
        "emit-boxes-yaml", "emit-boxes-json", "no-figures", "headings-only",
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
            ["runtime"] = new(
                "pdf runtime <status|install|uninstall> [options]",
                "Checks, installs, or uninstalls the pinned ONNX runtime and DocLayout-YOLO weights.",
                Examples: ["mby pdf runtime status --json", "mby pdf runtime install --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["runtime status"] = new(
                "pdf runtime status",
                "Checks PDFium engine, ONNX runtime, active model, and cache status.",
                Examples: ["mby pdf runtime status --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["runtime install"] = new(
                "pdf runtime install [--provider directml|cpu] [--skip-model] [--force]",
                "Downloads pinned ONNX runtime and DocLayout-YOLO weights.",
                OptionsHelp: ["--provider <directml|cpu>", "--skip-model", "--force"],
                Examples: ["mby pdf runtime install --provider directml --json"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "skip-model", "force" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "provider" }),
            ["runtime uninstall"] = new(
                "pdf runtime uninstall [--keep-model]",
                "Removes downloaded ONNX runtime (and model unless --keep-model).",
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
                "pdf extract <pdfPath|docId> [selectors...] [--workspace dir] [--out-subdir assets] [--format png|jpg] [--include-caption] [--obfuscate-labels] [--emit-boxes-json|--emit-boxes-yaml] [--for relabel|diagram-explore] [--offline]",
                "Crops figures/tables from a PDF into workspace assets with optional label masking and normalized box emission.",
                OptionsHelp:
                [
                    "--workspace <dir>", "--out-subdir <subdir>", "--format <png|jpg>", "--dpi <72..600>", "--padding <0..100>",
                    "--confidence <0..1>", "--include-caption", "--obfuscate-labels", "--ignore-saved-masks",
                    "--style <solid|blur|pixelate|whiteout>", "--color <#RRGGBB>",
                    "--emit-boxes-json", "--emit-boxes-yaml", "--for <relabel|diagram-explore>",
                    "--table-format <image|markdown|both>", "--coords", "--tight-label-masks", "--mask-padding <0..64>",
                    "--split-panels", "--preserve-vectors", "--offline"
                ],
                Examples: ["mby pdf extract ./chapter1.pdf \"Figure 1.2\" --workspace . --emit-boxes-json --for relabel --json"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "include-caption", "obfuscate-labels", "ignore-saved-masks",
                    "emit-boxes-yaml", "emit-boxes-json", "coords", "tight-label-masks",
                    "split-panels", "preserve-vectors", "offline"
                },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "workspace", "out-subdir", "format", "for", "confidence", "dpi", "padding",
                    "mask-padding", "table-format", "style", "mask-style", "color", "mask-color"
                }),
            ["text"] = new(
                "pdf text <pdfPath|docId> [--workspace dir] [--pages 1-5|all] [--format markdown|json] [--headings-only] [--heading query] [--include-captions] [--offline] [-o file]",
                "Extracts cleaned Markdown, structured blocks, or heading outlines from a PDF.",
                OptionsHelp: ["--workspace <dir>", "--pages <range|all>", "--format <markdown|json>", "--headings-only", "--heading <query>", "--include-captions", "--offline", "-o, --out <file>"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "headings-only", "include-captions", "offline" },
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
                "pdf outline <docId|pdfPath> [--workspace dir] [--no-fallback] [--offline]",
                "Extracts hierarchical bookmark/heading outline with per-section figure, table, and equation counts.",
                OptionsHelp: ["--workspace <dir>", "--no-fallback  Return only native PDF bookmarks without heading-based fallback.", "--offline      Skip automatic ONNX runtime/model downloads when indexing an unindexed PDF."],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "no-fallback", "offline" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace" }),
            ["ocr"] = new(
                "pdf ocr <figureId> [--save-masks] [--dpi 200] [--style solid|blur|pixelate|whiteout] [--color #RRGGBB]",
                "Runs local Windows OCR on an indexed figure region and optionally persists detected words as label masks.",
                OptionsHelp: ["--save-masks", "--dpi <100..360>", "--style <mode>", "--color <#RRGGBB>"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "save-masks" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "dpi", "style", "color" }),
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
            ["add"] = new(
                "pdf add <docId> --page <n> --box <x,y,w,h> [--category cat] [--number num] [--label text] [--caption text] [--index n]",
                "Manually adds a figure region (in PDF points, e.g. on 612x792 page) to an indexed PDF.",
                OptionsHelp: ["--page <n>", "--box <x,y,w,h> (in PDF points)", "--category <cat>", "--number <num>", "--label <text>", "--caption <text>", "--index <n>"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "page", "box", "category", "number", "label", "caption", "index" }),
            ["patch"] = new(
                "pdf patch <docId|figureId> [--box x,y,w,h] [--category cat] [--number num] [--label text] [--caption text] [--title text] [--move n]",
                "Patches figure bounds (in PDF points)/metadata or document title.",
                OptionsHelp: ["--box <x,y,w,h> (in PDF points)", "--category <cat>", "--number <num>", "--label <text>", "--caption <text>", "--title <text>", "--move <n>"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "box", "category", "number", "label", "caption", "title", "move" }),
            ["rm"] = new(
                "pdf rm <docId|figureId>",
                "Removes a figure or indexed document from the PDF index.",
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["check"] = new(
                "pdf check <docId>",
                "Runs integrity checks on an indexed PDF document (exits 2 on errors).",
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["masks"] = new(
                "pdf masks <auto|list|add|rm|clear> <figureId> [options]",
                "Inspects or edits rectangle/polygon label obfuscation masks (in PDF points) on a figure.",
                Examples: ["mby pdf masks add Fig_... --rect 120,140,80,18 --label \"Atrium\" --json", "mby pdf masks list Fig_... --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["masks auto"] = new(
                "pdf masks auto <figureId> [--match text] [--style solid|blur|pixelate|whiteout] [--color #RRGGBB]",
                "Auto-detects text labels inside a figure and persists them as masks.",
                OptionsHelp: ["--match <text>   Comma-separated case-insensitive literal substring filter(s) for detected label text.", "--style <mode>", "--color <#RRGGBB>"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "match", "style", "color" }),
            ["masks list"] = new(
                "pdf masks list <figureId>",
                "Lists saved masks and detected labels for a figure.",
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["masks add"] = new(
                "pdf masks add <figureId> (--rect <x,y,w,h> | --poly <x1,y1;x2,y2;...>) [--label text] [--style mode] [--color #RRGGBB]",
                "Adds a rectangle or polygon mask (in PDF points) to a figure.",
                OptionsHelp: ["--rect <x,y,w,h> (in PDF points)", "--poly <x1,y1;...> (in PDF points)", "--label <text>", "--style <mode>", "--color <#RRGGBB>"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "rect", "box", "poly", "label", "style", "color" }),
            ["masks rm"] = new(
                "pdf masks rm <figureId> (<index> | --index <n>)",
                "Removes a 1-based mask from a figure.",
                OptionsHelp: ["--index <n>  1-based mask index."],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "index" }),
            ["masks clear"] = new(
                "pdf masks clear <figureId>",
                "Clears all saved masks from a figure.",
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["apply-spec"] = new(
                "pdf apply-spec <figureId|docId> [--topic image|relabel|diagram-explore|table|text|mcq|flashcard|spot-error|numeric|case] [--workspace dir] [--comp id] [--spec id] [--latex str] [--prefer-image]",
                "Extracts a PDF figure/table with spec-aware preset mapping and optionally writes it directly into a draft spec.",
                OptionsHelp: ["--topic <spec>", "--workspace <dir>", "--comp <compId>", "--spec <specId>", "--out-subdir <dir>", "--format <png|jpg>", "--dpi <n>", "--padding <n>", "--mask-padding <n>", "--include-caption", "--obfuscate-labels", "--coords", "--table-format <mode>", "--style <mode>", "--color <#RRGGBB>", "--tight-label-masks", "--split-panels", "--preserve-vectors", "--latex <str>", "--prefer-image"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "include-caption", "obfuscate-labels", "coords", "tight-label-masks", "split-panels", "preserve-vectors", "prefer-image" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "topic", "workspace", "comp", "spec", "out-subdir", "format", "dpi", "padding", "mask-padding", "table-format", "style", "mask-style", "color", "mask-color", "latex" }),
            ["batch-apply"] = new(
                "pdf batch-apply <items.json|-> [--workspace dir] [--article-comp id] [--quiz-comp id] [--format png|jpg] [--dpi n]",
                "Atomically extracts and appends multiple queued PDF figures/tables into the active workspace draft.",
                OptionsHelp: ["--workspace <dir>", "--article-comp <id>", "--quiz-comp <id>", "--out-subdir <dir>", "--format <png|jpg>", "--dpi <n>"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace", "article-comp", "quiz-comp", "out-subdir", "format", "dpi" }),
            ["unpack-draft"] = new(
                "pdf unpack-draft <docId|pdfPath> [--workspace dir] [--sections file|-] [--no-text] [--no-figures] [--no-tables] [--no-equations] [--format png|jpg] [--dpi n]",
                "Unpacks chapters/sections of a PDF directly into Article components and cited specs in the active draft.",
                OptionsHelp: ["--workspace <dir>", "--sections <file|->", "--out-subdir <dir>", "--no-text", "--no-figures", "--no-tables", "--no-equations", "--format <png|jpg>", "--dpi <n>"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "no-text", "no-figures", "no-tables", "no-equations" },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "workspace", "sections", "out-subdir", "format", "dpi" }),
            ["resolve-citation"] = new(
                "pdf resolve-citation --page <n> [--doc id] [--source-path path] [--figure id] [--region x,y,w,h]",
                "Resolves study card sourceCitation metadata back to an indexed PDF document, page, and normalized region.",
                OptionsHelp: ["--page <n> (required)", "--doc <docId>", "--source-path <path>", "--figure <figId>", "--region <x,y,w,h>"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "page", "doc", "source-path", "figure", "region" }),
            ["model"] = new(
                "pdf model <info|set|threshold|reset> [args...]",
                "Inspects or configures the ONNX layout detection model and thresholds.",
                Examples: ["mby pdf model info --json", "mby pdf model threshold 0.35 --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["model info"] = new(
                "pdf model info",
                "Shows the active ONNX layout detection model and thresholds.",
                Examples: ["mby pdf model info --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["model set"] = new(
                "pdf model set <onnxPath> [--confidence 0.05..0.99] [--iou 0.1..0.95]",
                "Configures a custom ONNX layout detection model file and optional thresholds.",
                OptionsHelp: ["--confidence <0.05..0.99>", "--iou <0.1..0.95>"],
                Examples: ["mby pdf model set ./custom_layout.onnx --confidence 0.35 --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "confidence", "iou" }),
            ["model threshold"] = new(
                "pdf model threshold (<0.05..0.99> | --confidence <0.05..0.99>) [--iou <0.1..0.95>]",
                "Updates confidence and optional IoU detection thresholds for the active model.",
                OptionsHelp: ["--confidence <0.05..0.99>", "--iou <0.1..0.95>"],
                Examples: ["mby pdf model threshold 0.35 --iou 0.45 --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "confidence", "iou" }),
            ["model reset"] = new(
                "pdf model reset",
                "Resets the ONNX layout model and thresholds to built-in defaults.",
                Examples: ["mby pdf model reset --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["config"] = new(
                "pdf config <get|set|reset> [flags/options]",
                "Reads, updates, or resets persistent PDF extraction defaults.",
                Examples: ["mby pdf config get --json", "mby pdf config set --dpi 200 --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["config get"] = new(
                "pdf config get",
                "Reads persistent PDF extraction defaults.",
                Examples: ["mby pdf config get --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["config set"] = new(
                "pdf config set [flags/options]",
                "Updates persistent PDF extraction defaults.",
                OptionsHelp:
                [
                    "--format <png|jpg>", "--dpi <72..600>", "--quality <preset>", "--padding <0..100>",
                    "--mask-padding <0..20>", "--provider <directml|cpu>",
                    "--mask-style <solid|blur|pixelate|whiteout>", "--mask-color <#RRGGBB>", "--mask-mode <mode>",
                    "--table-format <image|markdown|both>", "--text-format <markdown|json>",
                    "--include-caption / --no-include-caption", "--include-metadata / --no-include-metadata",
                    "--emit-manifest / --no-emit-manifest", "--tight-bounds / --no-tight-bounds",
                    "--extract-contour / --no-extract-contour", "--prefer-polygon-masks / --no-prefer-polygon-masks",
                    "--auto-install / --no-auto-install", "--offline / --no-offline",
                    "--exclude-headers-footers / --no-exclude-headers-footers",
                    "--de-hyphenate / --no-de-hyphenate", "--normalize-ligatures / --no-normalize-ligatures",
                    "--tight-label-masks / --no-tight-label-masks", "--coords / --no-coords",
                    "--split-panels / --no-split-panels", "--preserve-vectors / --no-preserve-vectors"
                ],
                Examples: ["mby pdf config set --dpi 200 --format png --json"],
                AllowedFlagOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "include-caption", "no-include-caption", "tight-bounds", "no-tight-bounds",
                    "offline", "no-offline", "auto-install", "no-auto-install",
                    "extract-contour", "no-extract-contour", "include-metadata", "no-include-metadata",
                    "emit-manifest", "no-emit-manifest", "prefer-polygon-masks", "no-prefer-polygon-masks",
                    "exclude-headers-footers", "no-exclude-headers-footers",
                    "de-hyphenate", "no-de-hyphenate", "normalize-ligatures", "no-normalize-ligatures",
                    "coords", "no-coords", "tight-label-masks", "no-tight-label-masks",
                    "split-panels", "no-split-panels", "preserve-vectors", "no-preserve-vectors"
                },
                AllowedValueOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "format", "dpi", "quality", "padding", "provider", "mask-style", "mask-color", "mask-mode",
                    "table-format", "text-format", "mask-padding"
                }),
            ["config reset"] = new(
                "pdf config reset",
                "Resets persistent PDF extraction defaults back to factory values.",
                Examples: ["mby pdf config reset --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["cache"] = new(
                "pdf cache <status|clear> [--include-projects]",
                "Inspects or clears the disposable PDF document cache.",
                Examples: ["mby pdf cache status --json", "mby pdf cache clear --json"],
                AllowedFlagOptions: EmptySet,
                AllowedValueOptions: EmptySet),
            ["cache status"] = new(
                "pdf cache status",
                "Shows disposable PDF document cache size and document count.",
                Examples: ["mby pdf cache status --json"],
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
            Description: "Integrated native PDF intelligence engine for text, figures, outlines, OCR, KaTeX equations, page rendering, surgical box/mask editing, draft bridging, and ONNX runtime/model management.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            AllowedValueOptions: AllowedValues,
            Prerequisites: "Built-in PDFium engine is always available. Run 'mby pdf runtime install' once to download the optional ONNX runtime and DocLayout-YOLO weights.",
            Examples:
            [
                "mby pdf runtime status --json",
                "mby pdf unpack ./chapter1.pdf --workspace . --pattern sections --json",
                "mby pdf outline <docId> --json",
                "mby pdf ocr <figureId> --save-masks --json",
                "mby pdf latex <figureId> --json",
                "mby pdf apply-spec <figureId> --topic relabel --workspace . --comp quiz_1 --spec s1 --json",
                "mby pdf extract ./chapter1.pdf \"Figure 1.2\" --workspace . --emit-boxes-json --for relabel --json",
                "mby pdf masks add <figureId> --rect 120,140,80,18 --label \"Atrium\" --json"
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
                "add" => await HandleAddFigureAsync(context),
                "patch" => await HandlePatchTargetAsync(context),
                "rm" => await HandleRemoveTargetAsync(context),
                "check" => await HandleCheckDocumentAsync(context),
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
