(function () {
  const storageKey = "swlw.drawerWidth";
  const defaultWidth = 640;
  const minWidth = 320;

  let preferred = readPreferred();
  let drag = null;

  function readPreferred() {
    try {
      const value = Number(localStorage.getItem(storageKey));
      if (Number.isFinite(value) && value >= minWidth) return value;
    } catch {
      /* storage can be blocked */
    }
    return defaultWidth;
  }

  function writePreferred(width) {
    preferred = width;
    try {
      localStorage.setItem(storageKey, String(Math.round(width)));
    } catch {
      /* storage can be blocked */
    }
  }

  function appliedWidth(width) {
    const limit = window.innerWidth;
    if (!Number.isFinite(limit) || limit <= 0) return Math.round(width);
    const gutter = limit > minWidth + 48 ? 24 : 0;
    const max = Math.max(limit - gutter, 0);
    const min = Math.min(minWidth, max);
    return Math.round(Math.min(Math.max(width, min), max));
  }

  function apply() {
    const width = appliedWidth(preferred);
    const max = appliedWidth(window.innerWidth);
    document.documentElement.style.setProperty("--drawer-width", width + "px");
    document.querySelectorAll("button.drawer-resize").forEach((handle) => {
      handle.setAttribute("aria-valuemin", String(Math.min(minWidth, max)));
      handle.setAttribute("aria-valuemax", String(max));
      handle.setAttribute("aria-valuenow", String(width));
    });
  }

  function handleOf(event) {
    const target = event.target;
    return target && target.closest ? target.closest("button.drawer-resize") : null;
  }

  document.addEventListener("pointerdown", (event) => {
    const handle = handleOf(event);
    if (!handle || event.button !== 0) return;
    drag = {
      pointerId: event.pointerId,
      startX: event.clientX,
      startWidth: appliedWidth(preferred),
    };
    document.body.classList.add("drawer-resizing");
    try {
      handle.setPointerCapture(event.pointerId);
    } catch {
      /* The pointer can already be inactive. Move/up listeners still resize. */
    }
    handle.focus();
    event.preventDefault();
  });

  document.addEventListener("pointermove", (event) => {
    if (!drag || event.pointerId !== drag.pointerId) return;
    preferred = appliedWidth(drag.startWidth + (drag.startX - event.clientX));
    apply();
  });

  function endDrag(event) {
    if (!drag || (event && event.pointerId !== drag.pointerId)) return;
    writePreferred(appliedWidth(preferred));
    drag = null;
    document.body.classList.remove("drawer-resizing");
    apply();
  }

  document.addEventListener("pointerup", endDrag);
  document.addEventListener("pointercancel", endDrag);

  document.addEventListener("dblclick", (event) => {
    if (!handleOf(event)) return;
    writePreferred(defaultWidth);
    apply();
  });

  document.addEventListener("keydown", (event) => {
    if (!handleOf(event)) return;
    const step = event.shiftKey ? 80 : 32;
    if (event.key === "ArrowLeft") {
      event.preventDefault();
      writePreferred(appliedWidth(preferred + step));
      apply();
    } else if (event.key === "ArrowRight") {
      event.preventDefault();
      writePreferred(appliedWidth(preferred - step));
      apply();
    }
  });

  window.addEventListener("resize", apply);

  const observer = new MutationObserver(apply);
  observer.observe(document.body, { childList: true, subtree: true });
  apply();
})();
