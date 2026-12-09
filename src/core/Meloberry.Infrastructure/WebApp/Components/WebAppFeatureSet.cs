using Meloberry.Infrastructure.WebApp;
using Meloberry.Infrastructure.WebApp.Specs;

namespace Meloberry.Infrastructure.WebApp.Components;

internal sealed record WebAppFeatureSet(
    bool HasMath,
    bool HasArticle,
    bool HasCallout,
    bool HasTable,
    bool HasDiagramExplore,
    bool HasReveal,
    bool HasQuizBundle,
    bool HasMcq,
    bool HasFlashcard,
    bool HasFillBlank,
    bool HasAssertionReason,
    bool HasSpotError,
    bool HasDiff,
    bool HasMechanism,
    bool HasRelabel,
    bool HasClassify,
    bool HasMatch,
    bool HasNumeric,
    bool HasCase,
    bool HasImages,
    bool HasNativeLinks,
    IReadOnlySet<string>? KatexFontFamilies = null)
{
    private static readonly string[] AmsSymbols =
    [
        "\\implies", "\\iff", "\\therefore", "\\because", "\\nexists", "\\varnothing",
        "\\nsubseteq", "\\nsupseteq", "\\lesssim", "\\gtrsim", "\\blacksquare", "\\square",
        "\\triangleleft", "\\triangleright", "\\varkappa", "\\digamma", "\\beth", "\\gimel",
        "\\daleth", "\\hbar", "\\hslash", "\\mho", "\\Finv", "\\Game", "\\Bbbk",
        "\\circledS", "\\yen", "\\checkmark", "\\maltese", "\\ulcorner", "\\urcorner",
        "\\llcorner", "\\lrcorner", "\\pitchfork", "\\bowtie", "\\Join", "\\ltimes",
        "\\rtimes", "\\leftthreetimes", "\\rightthreetimes", "\\backsimeq", "\\approxeq",
        "\\triangleq", "\\bumpeq", "\\Bumpeq", "\\doteqdot", "\\risingdotseq", "\\fallingdotseq",
        "\\eqcirc", "\\circeq", "\\lessdot", "\\gtrdot", "\\lll", "\\ggg", "\\lessapprox",
        "\\gtrapprox", "\\eqslantless", "\\eqslantgtr", "\\curlyeqprec", "\\curlyeqsucc",
        "\\preccurlyeq", "\\succcurlyeq", "\\precsim", "\\succsim", "\\precapprox", "\\succapprox",
        "\\subseteqq", "\\supseteqq", "\\Subset", "\\Supset", "\\sqsubset", "\\sqsupset",
        "\\curlywedge", "\\curlyvee", "\\veebar", "\\barwedge", "\\doublebarwedge",
        "\\divideontimes", "\\centerdot", "\\intercal", "\\circledast", "\\circledcirc",
        "\\circleddash", "\\dotplus", "\\boxplus", "\\boxminus", "\\boxtimes", "\\boxdot",
        "\\smallsetminus", "\\diagup", "\\diagdown", "\\nless", "\\ngtr", "\\nleq", "\\ngeq",
        "\\nleqslant", "\\ngeqslant", "\\lneq", "\\gneq", "\\lneqq", "\\gneqq",
        "\\lvertneqq", "\\gvertneqq", "\\lnapprox", "\\gnapprox", "\\nprec", "\\nsucc",
        "\\npreceq", "\\nsucceq", "\\precneqq", "\\succneqq", "\\precnapprox", "\\succnapprox",
        "\\nsim", "\\ncong", "\\nshortmid", "\\nshortparallel", "\\nmid", "\\nparallel",
        "\\nvdash", "\\nvDash", "\\nVdash", "\\nVDash", "\\ntriangleleft", "\\ntriangleright",
        "\\ntrianglelefteq", "\\ntrianglerighteq", "\\nsubseteqq", "\\nsupseteqq",
        "\\subsetneq", "\\supsetneq", "\\varsubsetneq", "\\varsupsetneq", "\\subsetneqq",
        "\\supsetneqq", "\\varsubsetneqq", "\\varsupsetneqq", "\\twoheadrightarrow",
        "\\twoheadleftarrow", "\\leftleftarrows", "\\rightrightarrows", "\\leftrightarrows",
        "\\rightleftarrows", "\\Lleftarrow", "\\Rrightarrow", "\\looparrowleft",
        "\\looparrowright", "\\leftrightharpoons", "\\rightleftharpoons", "\\curvearrowleft",
        "\\curvearrowright", "\\circlearrowleft", "\\circlearrowright", "\\Lsh", "\\Rsh",
        "\\upuparrows", "\\downdownarrows", "\\upharpoonleft", "\\upharpoonright",
        "\\downharpoonleft", "\\downharpoonright", "\\rightsquigarrow", "\\leftrightsquigarrow",
        "\\multimap", "\\nleftarrow", "\\nrightarrow", "\\nLeftarrow", "\\nRightarrow",
        "\\nleftrightarrow", "\\nLeftrightarrow"
    ];
    public bool HasAnyGradedQuestion =>
        HasMcq || HasFillBlank || HasAssertionReason || HasSpotError ||
        HasDiff || HasMechanism || HasRelabel || HasClassify ||
        HasMatch || HasNumeric || HasCase;

    public bool HasChoiceGrid => HasMcq || HasAssertionReason;
    public bool HasRatingRow => HasFlashcard || HasRelabel;
    public bool HasRecallMatching => HasFillBlank || HasSpotError || HasDiff || HasRelabel;
    public bool HasBlankInput => HasFillBlank || HasDiff || HasRelabel;
    public bool HasNoErrorToggle => HasSpotError || HasDiff;
    public bool HasDragAndDrop => HasDiff || HasMechanism || HasRelabel || HasClassify || HasMatch;

    public static readonly WebAppFeatureSet All = new(
        HasMath: true, HasArticle: true, HasCallout: true, HasTable: true,
        HasDiagramExplore: true, HasReveal: true, HasQuizBundle: true, HasMcq: true,
        HasFlashcard: true, HasFillBlank: true, HasAssertionReason: true, HasSpotError: true,
        HasDiff: true, HasMechanism: true, HasRelabel: true, HasClassify: true, HasMatch: true,
        HasNumeric: true, HasCase: true, HasImages: true, HasNativeLinks: true);

    public static WebAppFeatureSet Analyze(
        IReadOnlyList<SlidingWebAppGenerator.SlideRenderModel> slides,
        IReadOnlyDictionary<string, SlidingWebAppGenerator.LinkCardRenderModel>? linkCards,
        IReadOnlyDictionary<string, SlidingWebAppGenerator.SessionPreviewSidecarModel>? externalPreviews)
    {
        bool hasArticle = false, hasQuizBundle = false, hasMath = false;
        bool hasLinks = (linkCards is { Count: > 0 }) || (externalPreviews is { Count: > 0 });
        var katexFonts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void InspectHtml(string? html)
        {
            if (string.IsNullOrEmpty(html)) return;
            if (!hasLinks && html.Contains("mby-native-link", StringComparison.Ordinal))
                hasLinks = true;
            if (html.Contains("class=\"math\"", StringComparison.Ordinal))
            {
                hasMath = true;
                if (html.Contains("\\mathfrak", StringComparison.Ordinal)) katexFonts.Add("Fraktur");
                if (html.Contains("\\mathcal", StringComparison.Ordinal)) katexFonts.Add("Caligraphic");
                if (html.Contains("\\mathscr", StringComparison.Ordinal)) katexFonts.Add("Script");
                if (html.Contains("\\mathtt", StringComparison.Ordinal) || html.Contains("\\texttt", StringComparison.Ordinal)) katexFonts.Add("Typewriter");
                if (html.Contains("\\mathsf", StringComparison.Ordinal) || html.Contains("\\textsf", StringComparison.Ordinal)) katexFonts.Add("SansSerif");
                if (!katexFonts.Contains("AMS") && (
                    html.Contains("\\mathbb", StringComparison.Ordinal) ||
                    html.Contains("\\textbb", StringComparison.Ordinal) ||
                    html.Contains("\\amsrm", StringComparison.Ordinal) ||
                    AmsSymbols.Any(sym => html.Contains(sym, StringComparison.Ordinal))))
                {
                    katexFonts.Add("AMS");
                }
            }
        }

        WebAppFeatureAccumulator acc = null!;

        void VisitSlide(SlidingWebAppGenerator.SlideRenderModel s)
        {
            if (string.Equals(s.Kind, "article", StringComparison.OrdinalIgnoreCase))
            {
                hasArticle = true;
                foreach (var b in s.ArticleBlocks ?? [])
                {
                    InspectHtml(b.TextHtml);
                    InspectHtml(b.CaptionHtml);
                    InspectHtml(b.TitleHtml);
                    if (!string.IsNullOrWhiteSpace(b.ImagePath)) acc.HasImages = true;

                    if (WebSpecRendererRegistry.Default.TryGetByKind(b.Kind, out var blockRenderer))
                        blockRenderer.ContributeBlockFeatures(b, acc);
                }
                return;
            }

            if (string.Equals(s.Kind, "quiz", StringComparison.OrdinalIgnoreCase))
            {
                hasQuizBundle = true;
                foreach (var q in s.Questions ?? []) VisitSlide(q);
                return;
            }

            if (WebSpecRendererRegistry.Default.TryGetByKind(s.Kind, out var qRenderer))
                qRenderer.ContributeQuestionFeatures(s, acc);
        }

        acc = new WebAppFeatureAccumulator(InspectHtml, VisitSlide);

        if (linkCards is not null)
        {
            foreach (var lc in linkCards.Values)
            {
                if (!string.IsNullOrWhiteSpace(lc.ImagePath)) acc.HasImages = true;
                InspectHtml(lc.TextHtml);
            }
        }

        foreach (var slide in slides) VisitSlide(slide);

        return new WebAppFeatureSet(
            hasMath, hasArticle, acc.HasCallout, acc.HasTable, acc.HasDiagramExplore, acc.HasReveal,
            hasQuizBundle, acc.HasMcq, acc.HasFlashcard, acc.HasFillBlank, acc.HasAssertionReason,
            acc.HasSpotError, acc.HasDiff, acc.HasMechanism, acc.HasRelabel, acc.HasClassify,
            acc.HasMatch, acc.HasNumeric, acc.HasCase, acc.HasImages, hasLinks, katexFonts);
    }
}
