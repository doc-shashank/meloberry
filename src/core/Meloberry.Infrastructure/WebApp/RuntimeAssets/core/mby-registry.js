(function () {
  const MBY = (window.MBY = window.MBY || {});
  MBY.blocks = MBY.blocks || {};
  MBY.questions = MBY.questions || {};
  MBY.helpers = MBY.helpers || {};
  MBY.search = MBY.search || {};
  MBY.blockSearch = MBY.blockSearch || {};
  MBY.gradedKinds = MBY.gradedKinds || {};
  MBY.kindLabels = MBY.kindLabels || {};
  MBY.blockSpecs = MBY.blockSpecs || {};
  MBY.questionSpecs = MBY.questionSpecs || {};
  MBY.features = MBY.features || [];
  MBY.featureMap = MBY.featureMap || {};
  MBY.layoutMaps = MBY.layoutMaps || { value: {}, color: {} };

  MBY.registerBlock = function registerBlock(kind, def) {
    if (!kind || !def) return;
    const spec = { kind, ...def };
    MBY.blockSpecs[kind] = spec;
    if (typeof spec.render === 'function') MBY.blocks[kind] = spec.render;
    if (typeof spec.search === 'function') MBY.blockSearch[kind] = spec.search;
    if (spec.label) MBY.kindLabels[kind] = spec.label;
    if (spec.layoutVars) Object.assign(MBY.layoutMaps.value, spec.layoutVars);
    if (spec.colorVars) Object.assign(MBY.layoutMaps.color, spec.colorVars);
  };

  MBY.registerQuestion = function registerQuestion(kind, def) {
    if (!kind || !def) return;
    const spec = { kind, ...def };
    MBY.questionSpecs[kind] = spec;
    if (typeof spec.render === 'function') MBY.questions[kind] = spec.render;
    if (typeof spec.search === 'function') MBY.search[kind] = spec.search;
    if (spec.graded) MBY.gradedKinds[kind] = true;
    if (spec.label) MBY.kindLabels[kind] = spec.label;
    if (spec.layoutVars) Object.assign(MBY.layoutMaps.value, spec.layoutVars);
    if (spec.colorVars) Object.assign(MBY.layoutMaps.color, spec.colorVars);
  };

  MBY.registerFeature = function registerFeature(id, def) {
    if (!id || !def) return;
    const feat = { id, priority: 100, ...def };
    const existingIdx = MBY.features.findIndex(f => f.id === id);
    if (existingIdx >= 0) MBY.features[existingIdx] = feat;
    else MBY.features.push(feat);
    MBY.features.sort((a, b) => (a.priority ?? 100) - (b.priority ?? 100));
    MBY.featureMap[id] = feat;
  };
})();
