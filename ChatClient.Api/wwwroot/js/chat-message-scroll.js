// Each mounted transcript owns its follow-tail state and observers.
(() => {
    class ChatMessageScroll extends HTMLElement {
        connectedCallback() {
            this.followTail = true;
            this.userScrollUntil = 0;
            this.markUserScroll = () => {
                this.userScrollUntil = performance.now() + 500;
            };
            this.onScroll = () => {
                const atEnd = this.scrollHeight - this.clientHeight - this.scrollTop <= 24;
                if (atEnd) this.followTail = true;
                // Layout changes and queued events from our own scrolling must
                // not turn following off. Only an intentional user scroll can.
                else if (performance.now() <= this.userScrollUntil) this.followTail = false;
                else if (this.followTail) this.scheduleFollow();
            };
            this.onScrollKey = event => {
                if (["ArrowUp", "ArrowDown", "PageUp", "PageDown", "Home", "End", " "].includes(event.key))
                    this.markUserScroll();
            };
            this.onScrollbarDrag = event => {
                const bounds = this.getBoundingClientRect();
                const scrollbarWidth = this.offsetWidth - this.clientWidth;
                if (event.buttons && scrollbarWidth > 0 && event.clientX >= bounds.right - scrollbarWidth - 2)
                    this.markUserScroll();
            };
            this.addEventListener('scroll', this.onScroll, { passive: true });
            this.addEventListener('wheel', this.markUserScroll, { passive: true });
            this.addEventListener('touchmove', this.markUserScroll, { passive: true });
            this.addEventListener('keydown', this.onScrollKey);
            this.addEventListener('pointerdown', this.onScrollbarDrag);
            this.addEventListener('pointermove', this.onScrollbarDrag);

            this.resizeObserver = new ResizeObserver(() => this.scheduleFollow());
            this.resizeObserver.observe(this);
            this.mutationObserver = new MutationObserver(() => {
                this.observeContent();
                this.scheduleFollow();
            });
            this.mutationObserver.observe(this, { childList: true, subtree: true, characterData: true, attributes: true });
            this.observeContent();
            this.scheduleFollow();
        }

        observeContent() {
            const content = this.firstElementChild;
            if (content === this.content) return;
            if (this.content) this.resizeObserver.unobserve(this.content);
            this.content = content;
            if (content) this.resizeObserver.observe(content);
        }

        follow() {
            if (this.followTail && this.isConnected)
                this.scrollTop = this.scrollHeight;
        }

        scheduleFollow() {
            if (!this.followTail || !this.isConnected || this.followFrame) return;
            this.followFrame = requestAnimationFrame(() => {
                this.followFrame = 0;
                this.follow();
                // Blazor and the browser can still adjust layout or focus in
                // the same frame; repeat once after that adjustment.
                if (this.followTail && this.isConnected)
                    this.followFrame = requestAnimationFrame(() => {
                        this.followFrame = 0;
                        this.follow();
                    });
            });
        }

        resume() {
            if (!this.isConnected) return;
            this.userScrollUntil = 0;
            this.followTail = true;
            this.follow();
            this.scheduleFollow();
        }

        disconnectedCallback() {
            if (this.followFrame) cancelAnimationFrame(this.followFrame);
            this.followFrame = 0;
            this.removeEventListener('scroll', this.onScroll);
            this.removeEventListener('wheel', this.markUserScroll);
            this.removeEventListener('touchmove', this.markUserScroll);
            this.removeEventListener('keydown', this.onScrollKey);
            this.removeEventListener('pointerdown', this.onScrollbarDrag);
            this.removeEventListener('pointermove', this.onScrollbarDrag);
            this.resizeObserver?.disconnect();
            this.mutationObserver?.disconnect();
            this.content = null;
        }
    }

    customElements.define('chat-message-scroll', ChatMessageScroll);
    window.chatMessageScroll = {
        follow: element => element?.follow(),
        resume: element => element?.resume(),
        revealElement: id => {
            const target = document.getElementById(id);
            if (!target) return;
            const scroller = target.closest('chat-message-scroll');
            if (scroller) {
                scroller.followTail = false;
                scroller.userScrollUntil = performance.now() + 500;
            }
            target.scrollIntoView({ block: 'center', inline: 'nearest', behavior: 'instant' });
        }
    };
})();
