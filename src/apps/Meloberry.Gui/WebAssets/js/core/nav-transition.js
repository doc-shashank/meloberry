const NAV_ANIM_CLASSES = [
  "nav-enter-forward",
  "nav-exit-forward",
  "nav-enter-back",
  "nav-exit-back",
  "animating-out"
];

function prefersReducedMotion() {
  return typeof window !== "undefined" &&
    typeof window.matchMedia === "function" &&
    window.matchMedia("(prefers-reduced-motion: reduce)").matches;
}

function cancelNavTransition(el) {
  if (!el) return;
  if (typeof el._navCancel === "function") {
    const fn = el._navCancel;
    el._navCancel = null;
    fn();
  }
  if (el._navCleanupTimer) {
    clearTimeout(el._navCleanupTimer);
    el._navCleanupTimer = null;
  }
}

/**
 * Performs an Android Navigation-style dual-pane horizontal transition between two top-level .view-panel elements.
 */
export function transitionViewPanels(viewportEl, prevPanel, nextPanel, direction = "none") {
  const panels = Array.from((viewportEl || document).querySelectorAll(".view-panel"));
  for (const p of panels) {
    cancelNavTransition(p);
    p.classList.remove(...NAV_ANIM_CLASSES);
  }

  const shouldAnimate =
    !prefersReducedMotion() &&
    prevPanel &&
    nextPanel &&
    prevPanel !== nextPanel &&
    (direction === "forward" || direction === "back");

  for (const p of panels) {
    const isNext = p === nextPanel;
    const isPrevExiting = shouldAnimate && p === prevPanel;
    p.classList.toggle("active", isNext);
    p.inert = !isNext;
    p.setAttribute("aria-hidden", isNext ? "false" : "true");

    if (!isNext && !isPrevExiting) {
      p.classList.remove("active");
    }
  }

  if (!shouldAnimate) return;

  prevPanel.classList.add("animating-out");
  void nextPanel.offsetWidth;

  const enterCls = direction === "forward" ? "nav-enter-forward" : "nav-enter-back";
  const exitCls = direction === "forward" ? "nav-exit-forward" : "nav-exit-back";
  nextPanel.classList.add(enterCls);
  prevPanel.classList.add(exitCls);

  let settled = false;
  const cleanupListeners = () => {
    nextPanel.removeEventListener("animationend", onAnimEnd);
    prevPanel.removeEventListener("animationend", onAnimEnd);
    if (prevPanel._navCleanupTimer) {
      clearTimeout(prevPanel._navCleanupTimer);
      prevPanel._navCleanupTimer = null;
    }
    if (prevPanel._navCancel === cancel) prevPanel._navCancel = null;
    if (nextPanel._navCancel === cancel) nextPanel._navCancel = null;
  };

  const finish = () => {
    if (settled) return;
    settled = true;
    cleanupListeners();
    prevPanel.classList.remove(...NAV_ANIM_CLASSES);
    prevPanel.style.removeProperty("--chrome-offset");
    nextPanel.classList.remove(...NAV_ANIM_CLASSES);
  };

  const cancel = () => {
    if (settled) return;
    settled = true;
    cleanupListeners();
    prevPanel.style.removeProperty("--chrome-offset");
  };

  const onAnimEnd = (e) => {
    if (e.target !== nextPanel && e.target !== prevPanel) return;
    finish();
  };

  prevPanel._navCancel = cancel;
  nextPanel._navCancel = cancel;
  nextPanel.addEventListener("animationend", onAnimEnd);
  prevPanel.addEventListener("animationend", onAnimEnd);
  prevPanel._navCleanupTimer = setTimeout(finish, 320);
}

/**
 * Creates a reusable Android Navigation-like sliding pager inside a workflow container.
 */
export function createSlidingPager(hostEl, { viewportClass = "wf-nav-viewport", pageClass = "wf-nav-page" } = {}) {
  let viewport = null;
  let activePage = null;

  const ensureViewport = () => {
    if (viewport && viewport.isConnected && viewport.parentElement === hostEl) {
      return viewport;
    }
    hostEl.innerHTML = "";
    viewport = document.createElement("div");
    viewport.className = viewportClass;
    hostEl.appendChild(viewport);
    activePage = null;
    return viewport;
  };

  const clearOldExitingPages = () => {
    if (!viewport) return;
    for (const child of Array.from(viewport.children)) {
      if (child !== activePage) {
        cancelNavTransition(child);
        child.remove();
      }
    }
  };

  const transitionTo = (renderFn, direction = "none") => {
    const vp = ensureViewport();
    const prevPage = activePage && activePage.parentElement === vp ? activePage : null;
    const shouldAnimate =
      !prefersReducedMotion() &&
      prevPage &&
      (direction === "forward" || direction === "back");

    if (!shouldAnimate) {
      clearOldExitingPages();
      if (!prevPage) {
        const page = document.createElement("div");
        page.className = pageClass;
        vp.appendChild(page);
        activePage = page;
      } else {
        cancelNavTransition(prevPage);
        prevPage.className = pageClass;
        prevPage.inert = false;
        prevPage.setAttribute("aria-hidden", "false");
        activePage = prevPage;
      }
      renderFn(activePage);
      return activePage;
    }

    clearOldExitingPages();
    cancelNavTransition(prevPage);

    const prevScrollTop = prevPage.scrollTop;
    prevPage.inert = true;
    prevPage.setAttribute("aria-hidden", "true");
    prevPage.classList.remove(...NAV_ANIM_CLASSES);
    prevPage.scrollTop = prevScrollTop;

    const nextPage = document.createElement("div");
    nextPage.className = pageClass;
    vp.appendChild(nextPage);
    activePage = nextPage;
    renderFn(nextPage);

    void nextPage.offsetWidth;
    const enterCls = direction === "forward" ? "nav-enter-forward" : "nav-enter-back";
    const exitCls = direction === "forward" ? "nav-exit-forward" : "nav-exit-back";
    nextPage.classList.add(enterCls);
    prevPage.classList.add(exitCls);

    let settled = false;
    const cleanupListeners = () => {
      nextPage.removeEventListener("animationend", onAnimEnd);
      prevPage.removeEventListener("animationend", onAnimEnd);
      if (prevPage._navCleanupTimer) {
        clearTimeout(prevPage._navCleanupTimer);
        prevPage._navCleanupTimer = null;
      }
      if (prevPage._navCancel === cancel) prevPage._navCancel = null;
      if (nextPage._navCancel === cancel) nextPage._navCancel = null;
    };

    const finalize = () => {
      if (settled) return;
      settled = true;
      cleanupListeners();
      nextPage.classList.remove(...NAV_ANIM_CLASSES);
      if (prevPage.parentElement === vp && prevPage !== activePage) {
        prevPage.remove();
      }
    };

    const cancel = () => {
      if (settled) return;
      settled = true;
      cleanupListeners();
    };

    const onAnimEnd = (e) => {
      if (e.target !== nextPage && e.target !== prevPage) return;
      finalize();
    };

    prevPage._navCancel = cancel;
    nextPage._navCancel = cancel;
    nextPage.addEventListener("animationend", onAnimEnd);
    prevPage.addEventListener("animationend", onAnimEnd);
    prevPage._navCleanupTimer = setTimeout(finalize, 320);

    return nextPage;
  };

  return {
    transitionTo,
    getActivePage: () => (activePage && activePage.isConnected ? activePage : null)
  };
}
