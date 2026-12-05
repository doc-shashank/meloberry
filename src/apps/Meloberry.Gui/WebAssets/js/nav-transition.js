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

/**
 * Performs an Android Navigation-style dual-pane horizontal transition between two top-level .view-panel elements.
 */
export function transitionViewPanels(viewportEl, prevPanel, nextPanel, direction = "none") {
  const panels = Array.from((viewportEl || document).querySelectorAll(".view-panel"));
  for (const p of panels) {
    if (p._navCleanupTimer) {
      clearTimeout(p._navCleanupTimer);
      p._navCleanupTimer = null;
    }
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

  const finish = () => {
    if (prevPanel._navCleanupTimer) {
      clearTimeout(prevPanel._navCleanupTimer);
      prevPanel._navCleanupTimer = null;
    }
    prevPanel.classList.remove(...NAV_ANIM_CLASSES);
    nextPanel.classList.remove(...NAV_ANIM_CLASSES);
  };

  const onAnimEnd = (e) => {
    if (e.target !== nextPanel && e.target !== prevPanel) return;
    nextPanel.removeEventListener("animationend", onAnimEnd);
    prevPanel.removeEventListener("animationend", onAnimEnd);
    finish();
  };

  nextPanel.addEventListener("animationend", onAnimEnd);
  prevPanel.addEventListener("animationend", onAnimEnd);
  prevPanel._navCleanupTimer = setTimeout(() => {
    nextPanel.removeEventListener("animationend", onAnimEnd);
    prevPanel.removeEventListener("animationend", onAnimEnd);
    finish();
  }, 320);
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
        if (child._navCleanupTimer) {
          clearTimeout(child._navCleanupTimer);
          child._navCleanupTimer = null;
        }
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
        if (prevPage._navCleanupTimer) {
          clearTimeout(prevPage._navCleanupTimer);
          prevPage._navCleanupTimer = null;
        }
        prevPage.className = pageClass;
        prevPage.inert = false;
        prevPage.setAttribute("aria-hidden", "false");
        activePage = prevPage;
      }
      renderFn(activePage);
      return activePage;
    }

    clearOldExitingPages();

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

    const finalize = () => {
      if (prevPage._navCleanupTimer) {
        clearTimeout(prevPage._navCleanupTimer);
        prevPage._navCleanupTimer = null;
      }
      nextPage.classList.remove(...NAV_ANIM_CLASSES);
      if (prevPage.parentElement === vp && prevPage !== activePage) {
        prevPage.remove();
      }
    };

    const onAnimEnd = (e) => {
      if (e.target !== nextPage && e.target !== prevPage) return;
      nextPage.removeEventListener("animationend", onAnimEnd);
      prevPage.removeEventListener("animationend", onAnimEnd);
      finalize();
    };

    nextPage.addEventListener("animationend", onAnimEnd);
    prevPage.addEventListener("animationend", onAnimEnd);
    prevPage._navCleanupTimer = setTimeout(() => {
      nextPage.removeEventListener("animationend", onAnimEnd);
      prevPage.removeEventListener("animationend", onAnimEnd);
      finalize();
    }, 320);

    return nextPage;
  };

  return {
    transitionTo,
    getActivePage: () => (activePage && activePage.isConnected ? activePage : null),
    reset: () => {
      viewport = null;
      activePage = null;
      hostEl.innerHTML = "";
    }
  };
}
