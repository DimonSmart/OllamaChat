// Browser-local layout preferences are independent of agent/session state.
window.chatNavigation = (() => {
    const key = "ollamachat.chat-layout.v1";
    const instances = new WeakMap();
    const clamp = n => Math.max(180, Math.min(480, Math.round(n)));

    function attach(root) {
        if (!root || instances.has(root)) return;
        const media = matchMedia("(max-width: 959px)");
        const toggle = root.querySelector(".chat-navigation-toggle");
        const panel = root.querySelector(".chat-navigation-panel");
        const handle = root.querySelector(".chat-navigation-resizer");
        const scrim = root.querySelector(".chat-navigation-scrim");
        const abort = new AbortController();
        const on = (el, name, fn) => el.addEventListener(name, fn, { signal: abort.signal });
        let width = 260, desktopOpen = true, mobileOpen = false, drag = null;
        try {
            const saved = JSON.parse(localStorage.getItem(key) || "null");
            if (Number.isFinite(saved?.width)) width = clamp(saved.width);
            if (typeof saved?.visible === "boolean") desktopOpen = saved.visible;
        } catch { /* Browser storage is optional. */ }
        function persist() {
            try { localStorage.setItem(key, JSON.stringify({ width, visible: desktopOpen })); }
            catch { /* Continue with in-memory layout. */ }
        }
        function render() {
            root.style.setProperty("--chat-sidebar-width", width + "px");
            root.dataset.desktopOpen = String(desktopOpen);
            root.dataset.mobileOpen = String(mobileOpen);
            toggle.setAttribute("aria-expanded", String(media.matches ? mobileOpen : desktopOpen));
            handle.setAttribute("aria-valuenow", String(width));
        }
        function closeMobile(restoreFocus = false) {
            mobileOpen = false;
            render();
            if (restoreFocus) toggle.focus();
        }
        on(toggle, "click", () => {
            if (media.matches) {
                mobileOpen = !mobileOpen;
                render();
                if (mobileOpen) panel.querySelector(".open-chat-list button")?.focus();
                else toggle.focus();
            } else {
                desktopOpen = !desktopOpen;
                render();
                persist();
            }
        });
        on(scrim, "click", () => closeMobile(true));
        on(root, "keydown", e => {
            if (e.key === "Escape" && media.matches && mobileOpen && !e.defaultPrevented) {
                closeMobile(true);
            }
        });
        on(panel, "click", e => {
            if (media.matches && e.target.closest(".open-chat-select, .open-chat-list > .mud-button-root"))
                closeMobile(true);
        });
        on(media, "change", () => { mobileOpen = false; render(); });
        on(handle, "pointerdown", e => {
            if (e.button !== 0 || media.matches) return;
            e.preventDefault();
            drag = { id: e.pointerId, x: e.clientX, width };
            handle.setPointerCapture(e.pointerId);
        });
        on(handle, "pointermove", e => {
            if (drag?.id !== e.pointerId) return;
            width = clamp(drag.width + e.clientX - drag.x);
            render();
        });
        function finish(e) {
            if (drag?.id !== e.pointerId) return;
            drag = null;
            persist();
        }
        on(handle, "pointerup", finish);
        on(handle, "pointercancel", finish);
        on(handle, "lostpointercapture", finish);
        on(handle, "keydown", e => {
            if (!["ArrowLeft", "ArrowRight", "Home", "End"].includes(e.key)) return;
            e.preventDefault();
            width = clamp(e.key === "Home" ? 180 : e.key === "End" ? 480 : width + (e.key === "ArrowRight" ? 10 : -10));
            render();
            persist();
        });
        instances.set(root, abort);
        render();
        root.dataset.layoutReady = "true";
    }
    function detach(root) {
        if (!root) return;
        instances.get(root)?.abort();
        instances.delete(root);
    }
    return { attach, detach };
})();
