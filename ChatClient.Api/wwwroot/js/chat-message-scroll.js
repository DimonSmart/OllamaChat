// Each mounted transcript owns its follow-tail state and observers.
(() => {
    class ChatMessageScroll extends HTMLElement {
        connectedCallback() {
            this.followTail = true;
            this.lastScrollTop = this.scrollTop;
            this.onScroll = () => {
                const top = this.scrollTop;
                const atEnd = this.scrollHeight - this.clientHeight - top <= 24;
                // Content can grow between a programmatic scroll and its queued
                // scroll event. Do not interpret that unchanged position as
                // the user scrolling up. Only an actual upward movement pauses.
                if (atEnd) this.followTail = true;
                else if (top < this.lastScrollTop - 1) this.followTail = false;
                this.lastScrollTop = top;
            };
            this.addEventListener('scroll', this.onScroll, { passive: true });

            this.resizeObserver = new ResizeObserver(() => this.follow());
            this.resizeObserver.observe(this);
            this.mutationObserver = new MutationObserver(() => {
                this.observeContent();
                this.follow();
            });
            this.mutationObserver.observe(this, { childList: true });
            this.observeContent();
            this.follow();
        }

        observeContent() {
            const content = this.firstElementChild;
            if (content === this.content) return;
            if (this.content) this.resizeObserver.unobserve(this.content);
            this.content = content;
            if (content) this.resizeObserver.observe(content);
        }

        follow() {
            if (this.followTail && this.isConnected) {
                this.scrollTop = this.scrollHeight;
                this.lastScrollTop = this.scrollTop;
            }
        }

        resume() {
            if (!this.isConnected) return;
            this.followTail = true;
            this.follow();
        }

        disconnectedCallback() {
            this.removeEventListener('scroll', this.onScroll);
            this.resizeObserver?.disconnect();
            this.mutationObserver?.disconnect();
            this.content = null;
        }
    }

    customElements.define('chat-message-scroll', ChatMessageScroll);
    window.chatMessageScroll = {
        follow: element => element?.follow(),
        resume: element => element?.resume()
    };
})();
