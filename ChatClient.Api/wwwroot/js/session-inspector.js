const key = 'ollamaChat.sessionInspector';
const states = new WeakMap();
const clamp = width => Math.max(280, Math.min(720, Math.round(width)));
function read() { try { return JSON.parse(localStorage.getItem(key)) || {}; } catch { return {}; } }
function write(prefs) { try { localStorage.setItem(key, JSON.stringify(prefs)); } catch {} }
function resize(root, state, width) {
    state.width = clamp(width);
    root.style.setProperty('--inspector-width', state.width + 'px');
    root.querySelector('.session-inspector-resizer')?.setAttribute('aria-valuenow', String(state.width));
}
export function attach(root) {
    const saved = read();
    const state = { open: saved.open === true, tab: typeof saved.tab === 'string' ? saved.tab : 'Overview', width: Number.isFinite(saved.width) ? clamp(saved.width) : 400 };
    const persist = () => write({open:state.open, tab:state.tab, width:state.width});
    let drag;
    const down = e => {
        if (!e.target.closest('.session-inspector-resizer') || e.button !== 0) return;
        const handle = e.target;
        drag = { id:e.pointerId, start:e.clientX, width:handle.parentElement.getBoundingClientRect().width };
        handle.setPointerCapture(e.pointerId);
        e.preventDefault();
    };
    const move = e => { if (drag?.id === e.pointerId) resize(root,state,drag.width + drag.start-e.clientX); };
    const up = e => { if (drag?.id === e.pointerId) { drag=undefined; persist(); } };
    const keydown = e => {
        if (!e.target.closest('.session-inspector-resizer')) return;
        const delta = e.key === 'ArrowLeft' ? 20 : e.key === 'ArrowRight' ? -20 : 0;
        if (delta) { e.preventDefault(); resize(root,state,state.width+delta); persist(); }
    };
    root.addEventListener('pointerdown',down);
    root.addEventListener('pointermove',move);
    root.addEventListener('pointerup',up);
    root.addEventListener('pointercancel',up);
    root.addEventListener('keydown',keydown);
    state.cleanup=()=>{root.removeEventListener('pointerdown',down);root.removeEventListener('pointermove',move);root.removeEventListener('pointerup',up);root.removeEventListener('pointercancel',up);root.removeEventListener('keydown',keydown);};
    states.set(root,state); resize(root,state,state.width);
    return {open:state.open,tab:state.tab};
}
export function sync(root) { const state=states.get(root); if(state) resize(root,state,state.width); }
export function save(root,open,tab) { const state=states.get(root); if(state){state.open=open;state.tab=tab;write({open,tab,width:state.width});} }
export function detach(root) { states.get(root)?.cleanup(); states.delete(root); }
