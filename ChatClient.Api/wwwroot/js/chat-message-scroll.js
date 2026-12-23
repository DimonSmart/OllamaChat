// Each mounted transcript owns its follow-tail state and observers.
(() => {
    class ChatMessageScroll extends HTMLElement {
        connectedCallback() {
            this.followTail = true;
            this.onScroll = () => {
                this.followTail = this.scrollHeight - this.clientHeight - this.scrollTop <= 24;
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
            if (this.followTail && this.isConnected)
                this.scrollTop = this.scrollHeight;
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
