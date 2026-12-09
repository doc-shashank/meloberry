(function (MBY) {
  const GREEK_CHAR_MAP = {
    'α': 'alpha', 'β': 'beta', 'γ': 'gamma', 'δ': 'delta', 'ε': 'epsilon', 'ϵ': 'epsilon',
    'ζ': 'zeta', 'η': 'eta', 'θ': 'theta', 'ϑ': 'theta', 'ι': 'iota', 'κ': 'kappa',
    'λ': 'lambda', 'μ': 'mu', 'µ': 'mu', 'ν': 'nu', 'ξ': 'xi', 'ο': 'omicron', 'π': 'pi',
    'ρ': 'rho', 'σ': 'sigma', 'ς': 'sigma', 'τ': 'tau', 'υ': 'upsilon', 'φ': 'phi', 'ϕ': 'phi',
    'χ': 'chi', 'ψ': 'psi', 'ω': 'omega',
    'Α': 'Alpha', 'Β': 'Beta', 'Γ': 'Gamma', 'Δ': 'Delta', 'Ε': 'Epsilon',
    'Ζ': 'Zeta', 'Η': 'Eta', 'Θ': 'Theta', 'Ι': 'Iota', 'Κ': 'Kappa',
    'Λ': 'Lambda', 'Μ': 'Mu', 'Ν': 'Nu', 'Ξ': 'Xi', 'Ο': 'Omicron', 'Π': 'Pi',
    'Ρ': 'Rho', 'Σ': 'Sigma', 'Τ': 'Tau', 'Υ': 'Upsilon', 'Φ': 'Phi',
    'Χ': 'Chi', 'Ψ': 'Psi', 'Ω': 'Omega'
  };
  const GREEK_CHAR_RE = /[αβγδεϵζηθϑικλμµνξοπρσςτυφϕχψωΑΒΓΔΕΖΗΘΙΚΛΜΝΞΟΠΡΣΤΥΦΧΨΩ]/g;

  function normalizeRecallAnswer(raw, caseSensitive) {
    let s = String(raw ?? '').trim().replace(/\s+/g, ' ');
    if (!caseSensitive) s = s.toLowerCase();
    s = s.replace(GREEK_CHAR_RE, ch => {
      const name = GREEK_CHAR_MAP[ch] || ch;
      return caseSensitive ? name : name.toLowerCase();
    });
    s = s.replace(/[‐‑‒–—−]/g, '-').replace(/[,.;:()]/g, ' ').replace(/\s+/g, ' ').trim();
    return s;
  }

  function levenshtein(a, b) {
    const m = a.length, n = b.length;
    const dp = Array.from({ length: m + 1 }, () => new Array(n + 1).fill(0));
    for (let i = 0; i <= m; i++) dp[i][0] = i;
    for (let j = 0; j <= n; j++) dp[0][j] = j;
    for (let i = 1; i <= m; i++) {
      for (let j = 1; j <= n; j++) {
        dp[i][j] = Math.min(dp[i - 1][j] + 1, dp[i][j - 1] + 1, dp[i - 1][j - 1] + (a[i - 1] === b[j - 1] ? 0 : 1));
      }
    }
    return dp[m][n];
  }

  function evaluateRecallMatch(userInput, acceptedAnswers, fuzzy, caseSensitive) {
    const uNorm = normalizeRecallAnswer(userInput, caseSensitive);
    if (!uNorm) return 'wrong';
    const uCompact = uNorm.replace(/[-\s]/g, '');
    for (const ans of (acceptedAnswers || [])) {
      const aNorm = normalizeRecallAnswer(ans, caseSensitive);
      if (uNorm === aNorm || uCompact === aNorm.replace(/[-\s]/g, '')) return 'exact';
    }
    if (fuzzy) {
      for (const ans of (acceptedAnswers || [])) {
        const aNorm = normalizeRecallAnswer(ans, caseSensitive);
        if (aNorm.length >= 6 && levenshtein(uNorm, aNorm) <= 1) return 'fuzzy';
        const aCompact = aNorm.replace(/[-\s]/g, '');
        if (aCompact.length >= 6 && levenshtein(uCompact, aCompact) <= 1) return 'fuzzy';
      }
    }
    return 'wrong';
  }

  MBY.helpers.normalizeRecallAnswer = normalizeRecallAnswer;
  MBY.helpers.evaluateRecallMatch = evaluateRecallMatch;
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
