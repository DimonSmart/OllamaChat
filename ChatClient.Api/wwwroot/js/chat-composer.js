// The same textarea remains mounted while its layout changes. No draft or caret
// is lost, and the transcript's existing ResizeObserver follows the composer.
window.chatComposer = (() => {
    const states = new Map();

    function layout(state) {
        const { input, root, main, leading, trailing } = state;
        if (!input.isConnected || main.clientWidth === 0) return;
        const style = getComputedStyle(input);
        const line = parseFloat(style.lineHeight) || 22;
        const padding = parseFloat(style.paddingTop) + parseFloat(style.paddingBottom);
        const gap = parseFloat(getComputedStyle(main).columnGap) || 0;
        // Test the width the textarea would have in the compact row, even when
        // expanded. Measuring at a stable width prevents wrap/un-wrap oscillation.
        const compactWidth = Math.max(32, main.clientWidth - leading.offsetWidth - trailing.offsetWidth - 2 * gap);
        input.style.width = compactWidth + "px";
        input.style.height = "0px";
        const expanded = input.scrollHeight > line + padding + 2;
        root.dataset.expanded = String(expanded);
        input.style.width = "";
        input.style.height = "0px";
        input.style.height = Math.max(34, input.scrollHeight) + "px";
        state.width = main.clientWidth;
    }

    function detach(id) {
        const state = states.get(id);
        if (!state) return;
        state.input.removeEventListener("input", state.onInput);
        state.observer.disconnect();
        states.delete(id);
    }

    function refresh(id) {
        const input = document.getElementById(id);
        if (!input) return;
        let state = states.get(id);
        if (state?.input !== input) {
            detach(id);
            const root = input.closest(".chat-composer");
            const main = root.querySelector(".chat-composer-main");
            state = { input, root, main, leading:main.querySelector(".chat-composer-leading"),
                trailing:main.querySelector(".chat-composer-trailing"), width:0 };
            state.onInput = () => layout(state);
            input.addEventListener("input", state.onInput);
            state.observer = new ResizeObserver(() => {
                if (state.width !== main.clientWidth) layout(state);
            });
            state.observer.observe(main);
            states.set(id, state);
        }
        layout(state);
    }

    return { refresh, detach };
})();
