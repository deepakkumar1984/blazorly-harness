function blazorlyTrackPin(element) {
    if (element.dataset.pinBound) return;
    element.dataset.pinBound = "1";
    element.dataset.pinned = "1";
    // Sticky follow state: unpin only on a genuine upward scroll — scrollTop moved
    // up AND the view is still far from the bottom. A bare upward move also happens
    // when the list shrinks (tail-window eviction drops a tall top node) and the
    // browser clamps scrollTop: that lands at the bottom and must re-pin, not unpin.
    let lastTop = element.scrollTop;
    element.addEventListener("scroll", () => {
        const top = element.scrollTop;
        const distFromBottom = element.scrollHeight - top - element.clientHeight;
        if (top < lastTop - 2 && distFromBottom > 160) {
            element.dataset.pinned = "0";
        } else if (distFromBottom < 160) {
            element.dataset.pinned = "1";
        }
        lastTop = top;
    });
}

window.blazorly = {
    focusById: function (id) { document.getElementById(id)?.focus(); },

    // Restart routing: a desktop-spawned engine is the Electron shell's child and only
    // that shell can bring it back; an attached or browser-hosted engine restarts itself.
    restartTarget: async function () {
        const desktop = window.blazorlyDesktop;
        if (!desktop || !desktop.isDesktop) return "server";
        try {
            const status = await desktop.getServerStatus();
            return status && status.attachMode ? "server" : "desktop";
        } catch {
            return "desktop";
        }
    },
    restartDesktopEngine: function () {
        return window.blazorlyDesktop?.restartServer();
    },
    // The circuit cannot rejoin a process it never met: poll until the restarted server
    // answers, then reload. Gives up after two minutes and reloads anyway, so a failed
    // restart surfaces the engine's error page instead of spinning forever.
    reloadWhenServerReturns: function () {
        let attempts = 0;
        const timer = setInterval(async () => {
            attempts += 1;
            try {
                // GET, not HEAD: endpoint routing does not always answer HEAD with 200.
                const res = await fetch(window.location.origin + "/", {
                    cache: "no-store",
                    credentials: "same-origin",
                });
                if (res.ok) {
                    clearInterval(timer);
                    window.location.reload();
                    return;
                }
            } catch {
                // still down; keep waiting
            }
            if (attempts >= 240) {
                clearInterval(timer);
                window.location.reload();
            }
        }, 500);
    },
    // Diagrams: the model writes ```mermaid fenced blocks; Markdig's diagrams extension
    // turns them into <pre class="mermaid"> (the code.language-mermaid shape is kept as a
    // fallback). Draw each settled one as a picture, keeping
    // the diagram text under a small toggle. Mermaid itself loads on first use from the
    // vendored copy in wwwroot, so pages without diagrams never pay for it and it works
    // offline. A diagram that cannot be drawn stays as text with a visible note — never
    // silently dropped. Blocks inside a still-streaming bubble are skipped and picked up
    // by a later pass once the step settles (Blazor replaces streaming HTML per delta).
    renderMermaid: async function () {
        const pending = () => [...document.querySelectorAll('.markdown pre.mermaid:not([data-mermaid]), .markdown code.language-mermaid:not([data-mermaid])')]
            .filter(el => {
                const bubble = el.closest(".bubble.assistant");
                return !bubble || (bubble.dataset.stepStatus !== "streaming" && bubble.dataset.stepStatus !== "thinking");
            });
        if (pending().length === 0) return;
        if (window.blazorly._mermaidBusy) { window.blazorly._mermaidAgain = true; return; }
        window.blazorly._mermaidBusy = true;
        try {
            if (!window.mermaid) {
                if (!window.blazorly._mermaidLoad) {
                    window.blazorly._mermaidLoad = new Promise((resolve, reject) => {
                        const script = document.createElement("script");
                        script.src = document.baseURI + "mermaid.min.js";
                        script.onload = resolve;
                        script.onerror = () => reject(new Error("mermaid.min.js failed to load"));
                        document.head.appendChild(script);
                    });
                }
                await window.blazorly._mermaidLoad;
            }
            // Re-read theme tokens each pass so new diagrams follow appearance changes.
            const css = getComputedStyle(document.documentElement);
            const token = name => css.getPropertyValue(name).trim();
            window.mermaid.initialize({
                startOnLoad: false,
                securityLevel: "strict",
                suppressErrorRendering: true,
                theme: "base",
                themeVariables: {
                    background: "transparent",
                    primaryColor: token("--bg-raised") || "#ffffff",
                    primaryTextColor: token("--text") || "#111111",
                    primaryBorderColor: token("--border-strong") || "#888888",
                    secondaryColor: token("--bg-overlay") || "#eeeeee",
                    tertiaryColor: token("--bg") || "#ffffff",
                    lineColor: token("--text-dim") || "#666666",
                    textColor: token("--text") || "#111111",
                    fontFamily: "inherit",
                },
            });
            for (const el of pending()) {
                if (!el.isConnected || el.dataset.mermaid) continue;
                el.dataset.mermaid = "drawing";
                const pre = el.tagName === "PRE" ? el : el.closest("pre") ?? el;
                const source = el.textContent ?? "";
                const id = "mmd-" + Math.random().toString(36).slice(2, 10);
                try {
                    const { svg } = await window.mermaid.render(id, source);
                    const wrap = document.createElement("div");
                    wrap.className = "mermaid-wrap";
                    const picture = document.createElement("div");
                    picture.className = "mermaid-diagram";
                    picture.setAttribute("role", "img");
                    picture.setAttribute("aria-label", "Diagram: " + source.replace(/\s+/g, " ").slice(0, 200));
                    picture.innerHTML = svg;
                    const details = document.createElement("details");
                    details.className = "mermaid-source";
                    const summary = document.createElement("summary");
                    summary.textContent = "Diagram text";
                    const sourcePre = document.createElement("pre");
                    sourcePre.textContent = source;
                    details.append(summary, sourcePre);
                    wrap.append(picture, details);
                    pre.replaceWith(wrap);
                } catch {
                    // Mermaid can leave a stray error node in <body>; remove it, keep the
                    // original text visible, and say plainly that drawing failed.
                    document.getElementById(id)?.remove();
                    document.getElementById("d" + id)?.remove();
                    el.dataset.mermaid = "failed";
                    const note = document.createElement("div");
                    note.className = "mermaid-error";
                    note.textContent = "This diagram could not be drawn. The diagram text is shown instead.";
                    pre.before(note);
                }
            }
        } catch {
            // The library itself failed to load: every diagram stays as readable text.
            // Mark nothing, so a later pass can retry; reset the loader so it can.
            window.blazorly._mermaidLoad = null;
        } finally {
            window.blazorly._mermaidBusy = false;
            if (window.blazorly._mermaidAgain) {
                window.blazorly._mermaidAgain = false;
                window.blazorly.renderMermaid();
            }
        }
    },
    revealWorkspaceTab: function (list) {
        if (!list) return;
        const reveal = () => {
            if (!list.isConnected) { list._tabResize?.disconnect(); return; }
            const active = list.querySelector(".code-tab.active");
            if (!active) return;
            const tabBounds = active.getBoundingClientRect();
            const listBounds = list.getBoundingClientRect();
            if (tabBounds.left < listBounds.left) list.scrollLeft += tabBounds.left - listBounds.left;
            else if (tabBounds.right > listBounds.right) list.scrollLeft += tabBounds.right - listBounds.right;
        };
        if (!list._tabResize) {
            list._tabResize = new ResizeObserver(reveal);
            list._tabResize.observe(list);
        }
        reveal();
    },
    scrollBottom: function (element, force) {
        if (!element) return;
        blazorlyTrackPin(element);
        if (force || element.dataset.pinned !== "0") {
            element.scrollTop = element.scrollHeight;
        }
    },
    // Tail-windowed transcript: only the newest nodes render. Near the top, ask
    // Blazor to prepend the next chunk, then hold the reading position against the
    // growth. The "show earlier" button grows via Blazor directly; this only holds.
    attachTopGrow: function (element, dotNetRef) {
        if (!element || element.dataset.growBound) return;
        element.dataset.growBound = "1";
        let growing = false;
        const holdAfterGrow = async () => {
            if (growing) return;
            growing = true;
            try {
                const oldHeight = element.scrollHeight, oldTop = element.scrollTop;
                for (let i = 0; i < 20; i++) {
                    await new Promise(r => setTimeout(r, 50));
                    if (!element.isConnected) return;
                    const height = element.scrollHeight;
                    if (height > oldHeight + 10) {
                        element.scrollTop = oldTop + (height - oldHeight);
                        return;
                    }
                }
            } finally {
                growing = false;
            }
        };
        element.addEventListener("scroll", async () => {
            if (growing || element.scrollTop > 400) return;
            let grew = false;
            try {
                grew = await dotNetRef.invokeMethodAsync("GrowTranscriptTop");
            } catch { return; }
            if (grew) await holdAfterGrow();
        });
        element.addEventListener("click", (e) => {
            if (!e.target.closest(".transcript-more")) return;
            holdAfterGrow();
        });
    },
    // Refresh-safe scroll: rows still stream in after first paint, so a single jump
    // can land above the final bottom. Re-jump while the height is still settling;
    // abort if the user scrolls up mid-settle or the element leaves the DOM.
    settleBottom: function (element) {
        if (!element) return;
        blazorlyTrackPin(element);
        element.dataset.pinned = "1";
        element.scrollTop = element.scrollHeight;
        let stable = 0, last = element.scrollHeight, ticks = 0;
        const timer = setInterval(() => {
            ticks++;
            if (!element.isConnected || element.dataset.pinned === "0" || ticks > 40) {
                clearInterval(timer);
                return;
            }
            const height = element.scrollHeight;
            if (height !== last) {
                stable = 0;
                last = height;
            } else {
                stable++;
            }
            element.scrollTop = element.scrollHeight;
            if (stable >= 4) clearInterval(timer);
        }, 150);
    },
    // Position anchored popovers in viewport coordinates so horizontal scroll containers
    // (e.g. mobile .session-status) never clip dropdown menus, and clamp within viewport bounds.
    clampMenu: function () {
        const margin = 12;
        const vw = document.documentElement.clientWidth;
        const vh = document.documentElement.clientHeight;
        document.querySelectorAll(".popover.anchored").forEach(el => {
            const anchor = el.closest(".chip-anchor");
            if (!anchor) return;
            const trigger = anchor.querySelector("button") || anchor;
            const rect = trigger.getBoundingClientRect();
            el.style.position = "fixed";
            el.style.transform = "";
            el.style.left = "0px";
            el.style.top = "0px";
            el.style.right = "auto";
            el.style.bottom = "auto";
            const pop = el.getBoundingClientRect();
            const alignRight = el.classList.contains("align-right")
                || el.classList.contains("run-menu")
                || el.classList.contains("session-overflow-menu");
            let left = alignRight ? (rect.right - pop.width) : rect.left;
            left = Math.max(margin, Math.min(left, vw - pop.width - margin));
            let top = rect.bottom + 6;
            if (top + pop.height > vh - margin && rect.top - pop.height - 6 >= margin) {
                top = rect.top - pop.height - 6;
            }
            const clampedTop = Math.round(Math.max(margin, top));
            el.style.left = Math.round(left) + "px";
            el.style.top = clampedTop + "px";
            el.style.maxHeight = Math.max(160, vh - clampedTop - margin) + "px";
        });
        if (!this._clampResizeBound) {
            this._clampResizeBound = true;
            window.addEventListener("resize", () => {
                if (document.querySelector(".popover.anchored")) window.blazorly.clampMenu();
            }, { passive: true });
        }
    },
    // In-app editor: the textarea owns the text so keystrokes stay in the page.
    // Blazor only hears dirty/save, and reads the value back when saving or switching tabs.
    editor: {
        bind: function (ta, gutter, dotNetRef, relativePath) {
            if (!ta) return;
            ta.editorState = { dotNetRef, relativePath, dirty: false };
            if (ta.dataset.editorBound) return;
            ta.dataset.editorBound = "1";
            const notify = method => {
                const state = ta.editorState;
                state.dotNetRef?.invokeMethodAsync(method, state.relativePath).catch(() => {});
            };
            const paint = () => {
                if (!gutter) return;
                const n = Math.max(1, ta.value.split("\n").length);
                if (gutter.dataset.n !== String(n)) {
                    gutter.dataset.n = String(n);
                    let text = "";
                    for (let i = 1; i <= n; i++) text += i + "\n";
                    gutter.textContent = text;
                }
                gutter.scrollTop = ta.scrollTop;
            };
            ta.addEventListener("scroll", paint);
            ta.addEventListener("editor-sync", paint);
            ta.addEventListener("input", () => {
                paint();
                if (!ta.editorState.dirty) {
                    ta.editorState.dirty = true;
                    notify("MarkDirty");
                }
            });
            ta.addEventListener("keydown", e => {
                if ((e.ctrlKey || e.metaKey) && (e.key === "s" || e.key === "S")) {
                    e.preventDefault();
                    notify("SaveFromEditor");
                    return;
                }
                if (e.key !== "Tab" || e.ctrlKey || e.metaKey || e.altKey) return;
                e.preventDefault();
                const start = ta.selectionStart, end = ta.selectionEnd;
                ta.setRangeText("  ", start, end, "end");
                ta.dispatchEvent(new Event("input", { bubbles: true }));
            });
            paint();
        },
        setText: function (ta, text, dirty) {
            if (!ta) return;
            if (ta.value !== (text ?? "")) ta.value = text ?? "";
            if (ta.editorState) ta.editorState.dirty = !!dirty;
            ta.dispatchEvent(new Event("editor-sync"));
        },
        saved: function (ta, text) {
            if (!ta) return false;
            const unchanged = ta.value === text;
            if (ta.editorState) ta.editorState.dirty = !unchanged;
            return unchanged;
        },
        getText: function (ta) {
            return ta ? ta.value : "";
        },
        repaint: function (ta) {
            if (ta) ta.dispatchEvent(new Event("editor-sync"));
        }
    },
    sidebar: {
        loadCollapsed: function () {
            try { return JSON.parse(localStorage.getItem("blazorly.sidebar.collapsed") ?? "null"); }
            catch { return null; }
        },
        saveCollapsed: function (ids) {
            try { localStorage.setItem("blazorly.sidebar.collapsed", JSON.stringify(ids ?? [])); } catch { }
        }
    },
    // Composer textarea: grow with its content up to the CSS max-height, and keep
    // the caret end of the text in view. Typing keeps the caret visible on its own,
    // but a large paste (or a programmatic value set) leaves the box scrolled to
    // the top — the tail, where the caret now sits, is what must stay visible.
    composer: {
        grow: function (ta, force) {
            if (!ta) return;
            // Skip re-measuring when neither the content nor the wrap width changed;
            // the per-render calls from Blazor then cost nothing while streaming.
            const sig = ta.value.length + ":" + ta.clientWidth;
            if (!force && ta.dataset.growSig === sig) return;
            ta.dataset.growSig = sig;
            ta.style.height = "auto";
            ta.style.height = ta.scrollHeight + "px"; // CSS max-height caps the growth
        },
        attach: function (ta) {
            if (!ta || ta.dataset.composerBound) return;
            ta.dataset.composerBound = "1";
            this.grow(ta, true);
            ta.addEventListener("input", () => {
                this.grow(ta, true);
                // Follow the bottom only while the caret sits at the end of the text;
                // editing an earlier line must not yank the view down.
                if (ta.selectionEnd === ta.value.length) ta.scrollTop = ta.scrollHeight;
            });
            // Rewrap on viewport changes needs a fresh measure even with same-length text.
            window.addEventListener("resize", () => this.grow(ta, true));
        },
        /// Paste or drop any file (image, PDF, doc, text) anywhere in the app. Files
        /// upload over HTTP to /api/session.uploadFile — NEVER through JS interop, whose
        /// SignalR messages cap at 32KB and would silently drop every real screenshot.
        /// Only the tiny result (id/name/kind strings) crosses the circuit afterward.
        /// Paste is claimed ONLY when the clipboard carries a file item — plain text
        /// pastes fall through untouched.
        attachImagePaste: function (ta, dotnetRef, clipInput, sessionId) {
            if (!ta || !dotnetRef) return;
            // One document listener serves every chat. Read its current destination
            // for each upload, then retain that destination until the upload finishes.
            const holder = (this._holder ??= {});
            holder.ref = dotnetRef;
            holder.ta = ta;
            holder.sessionId = sessionId;
            holder.upload = (file) => {
                if (!file || !holder.ta?.isConnected || !holder.ta.getClientRects().length) return false;
                const destination = holder.sessionId;
                const receiver = holder.ref;
                const form = new FormData();
                form.append("sessionId", destination);
                form.append("file", file, file.name || "pasted-file");
                fetch("/api/session.uploadFile", { method: "POST", body: form })
                    .then(r => r.ok ? r.json() : r.text().then(t => Promise.reject(new Error("upload " + r.status + ": " + t))))
                    .then(j => receiver.invokeMethodAsync("OnFileUploaded", destination, j.id, j.fileName, j.kind)
                        .catch(() => { /* circuit gone mid-upload; nothing to do */ }))
                    .catch(err => console.error("[blazorly] attach failed:", err));
                return true;
            };
            const hasFileItem = (e) => {
                const items = e.clipboardData?.items;
                if (!items) return false;
                for (let i = 0; i < items.length; i++) if (items[i].kind === "file") return true;
                return false;
            };
            if (!this._pasteBound) {
                this._pasteBound = true;
                // Paste bubbles to document from wherever it lands (composer, transcript,
                // anywhere), so one listener covers the focused AND the unfocused case.
                document.addEventListener("paste", (e) => {
                    if (!hasFileItem(e)) return; // text paste: let the browser handle it
                    const items = e.clipboardData.items;
                    let uploaded = false;
                    for (let i = 0; i < items.length; i++) {
                        if (items[i].kind === "file") uploaded = holder.upload(items[i].getAsFile()) || uploaded;
                    }
                    if (!uploaded) return;
                    e.preventDefault();
                    holder.ta.focus(); // the next action is typing a note or hitting Send
                });
            }
            if (!this._dropBound) {
                this._dropBound = true;
                // Dropping a file on the page would otherwise navigate away from the app;
                // claim the gesture and upload every dropped file instead.
                document.addEventListener("dragover", (e) => {
                    if (e.dataTransfer?.types?.includes("Files")) {
                        e.preventDefault();
                        e.dataTransfer.dropEffect = "copy";
                    }
                });
                document.addEventListener("drop", (e) => {
                    if (!e.dataTransfer?.files?.length) return;
                    e.preventDefault();
                    let uploaded = false;
                    for (const file of e.dataTransfer.files) uploaded = holder.upload(file) || uploaded;
                    if (uploaded) holder.ta.focus();
                });
            }
            // File input (paperclip button)
            if (clipInput && !clipInput.dataset.clipBound) {
                clipInput.dataset.clipBound = "1";
                clipInput.addEventListener("change", () => {
                    const file = clipInput.files?.[0];
                    if (holder.upload(file)) clipInput.value = "";
                });
            }
        },
    },
    // Drag handle that resizes the terminal drawer between min and max pixels.
    // upward: the dock sits under the chat, so dragging the handle up grows it.
    attachTerminalResize: function (handle, drawer, min, max, upward) {
        if (!handle || !drawer || handle.dataset.bound) return;
        handle.dataset.bound = "1";
        let dragging = false, startY = 0, startH = 0;
        handle.addEventListener("pointerdown", e => {
            dragging = true;
            startY = e.clientY;
            startH = drawer.getBoundingClientRect().height;
            handle.setPointerCapture(e.pointerId);
            document.body.style.cursor = "row-resize";
            e.preventDefault();
        });
        handle.addEventListener("pointermove", e => {
            if (!dragging) return;
            const delta = upward ? (startY - e.clientY) : (e.clientY - startY);
            const h = Math.min(max, Math.max(min, startH + delta));
            drawer.style.height = h + "px";
        });
        const stop = () => { dragging = false; document.body.style.cursor = ""; };
        handle.addEventListener("pointerup", stop);
        handle.addEventListener("pointercancel", stop);
    },
    modal: {
        _stack: [],
        open: function (element) {
            if (!element) return;
            const opener = document.activeElement instanceof HTMLElement ? document.activeElement : null;
            this._stack.push({ element, opener });
            window.blazorly.trapModalFocus(element);
            requestAnimationFrame(() => {
                if (!element.isConnected || element.contains(document.activeElement)) return;
                const controls = [...element.querySelectorAll('input:not([type="hidden"]), textarea, select, button:not(.modal-close), a[href]')]
                    .filter(control => !control.disabled && control.tabIndex >= 0 && control.getClientRects().length > 0);
                (controls[0] || element).focus({ preventScroll: true });
            });
        },
        close: function () {
            const entry = this._stack.pop();
            if (entry?.opener && entry.opener.isConnected) {
                try { entry.opener.focus({ preventScroll: true }); } catch { }
            }
        }
    },
    trapModalFocus: function (element) {
        if (!element || element.dataset.focusBound) return;
        element.dataset.focusBound = "1";
        element.addEventListener("keydown", event => {
            if (event.key !== "Tab") return;
            const controls = [...element.querySelectorAll('button, input, select, textarea, a[href], [tabindex]')]
                .filter(control => !control.disabled && control.tabIndex >= 0 && control.getClientRects().length > 0);
            const first = controls[0];
            const last = controls[controls.length - 1];
            if (event.shiftKey && document.activeElement === first) {
                event.preventDefault();
                last?.focus();
            } else if (!event.shiftKey && document.activeElement === last) {
                event.preventDefault();
                first?.focus();
            }
        });
    },
    viewportWidth: function () {
        return window.innerWidth || document.documentElement.clientWidth || 0;
    },
    clickElement: function (el) {
        if (el && typeof el.click === "function") el.click();
    },
    getTheme: function () {
        return window.blazorlyAppearance.get().preferences.theme;
    },
    setTheme: function (theme) {
        return window.blazorlyAppearance.update({ theme }).preferences.theme;
    },
    // Slash-command autocomplete: runs entirely in the browser (no round-trip per
    // keystroke). The server is contacted only when a command is picked.
    slash: {
        _s: null,
        attach: function (ta, menu, commands, dotnetRef) {
            if (!ta || !menu) return;
            if (this._s && this._s.ta === ta) {
                this._s.commands = commands;
                this._s.dotnet = dotnetRef;
                return;
            }
            const s = { ta, menu, commands, dotnet: dotnetRef, open: false, matches: [], highlight: 0 };
            this._s = s;
            ta.addEventListener("input", () => this._sync(s));
            ta.addEventListener("keydown", (e) => this._key(s, e));
            ta.addEventListener("blur", () => setTimeout(() => this._hide(s), 150));
        },
        _sync: function (s) {
            const v = s.ta.value;
            const bare = v.startsWith("/") && !v.includes(" ");
            if (!bare) { this._hide(s); return; }
            s.matches = s.commands.filter(c => c.name.toLowerCase().startsWith(v.toLowerCase()));
            if (s.matches.length === 0) { this._hide(s); return; }
            s.highlight = Math.min(s.highlight, s.matches.length - 1);
            this._render(s);
        },
        _render: function (s) {
            s.open = true;
            s.menu.style.display = "block";
            s.menu.innerHTML = s.matches.map((c, i) =>
                `<button type="button" class="command-option${i === s.highlight ? " hl" : ""}" data-i="${i}">` +
                `<code>${c.name}</code>${c.args ? `<span class="command-args">${c.args}</span>` : ""}` +
                `<span class="command-desc">${c.description}</span></button>`).join("");
            [...s.menu.querySelectorAll(".command-option")].forEach(btn => {
                btn.addEventListener("mousedown", (e) => {
                    e.preventDefault(); // keep textarea focus
                    this._pick(s, parseInt(btn.dataset.i, 10));
                });
            });
        },
        _pick: function (s, i) {
            const c = s.matches[i];
            if (!c) return;
            if (c.args) {
                s.ta.value = c.name + " ";
                this._hide(s);
                s.dotnet.invokeMethodAsync("CompleteSlash", c.name + " ");
            } else {
                s.ta.value = "";
                this._hide(s);
                s.dotnet.invokeMethodAsync("SubmitSlash", c.name);
            }
        },
        _key: function (s, e) {
            if (e.key === "Escape" && s.open) { this._hide(s); return; }
            if (e.key === "Enter" && !e.shiftKey && s.ta.value.trim().length > 0) {
                // Sending: suppress the default newline insert — it fires an input event
                // during the server round-trip and races the send with a mutated draft.
                e.preventDefault();
            }
            if (!s.open) this._sync(s);
            if (!s.open) return;
            if (e.key === "ArrowDown") {
                e.preventDefault();
                s.highlight = Math.min(s.highlight + 1, s.matches.length - 1);
                this._render(s);
            } else if (e.key === "ArrowUp") {
                e.preventDefault();
                s.highlight = Math.max(s.highlight - 1, 0);
                this._render(s);
            } else if (e.key === "Tab") {
                e.preventDefault();
                this._pick(s, s.highlight);
            }
        },
        _hide: function (s) {
            s.open = false;
            s.menu.style.display = "none";
            s.menu.innerHTML = "";
            s.matches = [];
            s.highlight = 0;
        },
        state: function () {
            const s = this._s;
            if (!s || !s.open || s.matches.length === 0) return { open: false };
            const c = s.matches[s.highlight];
            return { open: true, name: c.name, argsEmpty: !c.args };
        }
    },
    // @-file mention autocomplete: detects a trailing "@token" before the caret and
    // queries /api/session.files (debounced + cached). Picking rewrites the token in
    // place and dispatches an input event so the Blazor binder stays in sync.
    mention: {
        _s: null,
        attach: function (ta, menu, sessionId) {
            if (!ta || !menu) return;
            if (this._s && this._s.ta === ta) {
                if (this._s.sessionId !== sessionId) {
                    this._hide(this._s);
                    this._s.cache.clear();
                }
                this._s.sessionId = sessionId;
                return;
            }
            const s = { ta, menu, sessionId, open: false, matches: [], highlight: 0, at: -1, token: "", seq: 0, timer: null, cache: new Map() };
            this._s = s;
            ta.addEventListener("input", () => this._sync(s));
            ta.addEventListener("keydown", (e) => this._key(s, e));
            ta.addEventListener("blur", () => setTimeout(() => this._hide(s), 150));
        },
        _match: function (v, caret) {
            const before = v.slice(0, caret);
            const m = before.match(/(^|\s)@([A-Za-z0-9._~/+-]*)$/);
            if (!m) return null;
            return { at: before.length - m[2].length - 1, token: m[2] };
        },
        _sync: function (s) {
            const caret = s.ta.selectionStart ?? s.ta.value.length;
            const m = this._match(s.ta.value, caret);
            if (!m || m.token.length === 0) { this._hide(s); return; }
            s.at = m.at;
            s.token = m.token;
            if (s.cache.has(m.token)) { this._show(s, s.cache.get(m.token)); return; }
            clearTimeout(s.timer);
            const seq = ++s.seq;
            s.timer = setTimeout(async () => {
                try {
                    const res = await fetch(`/api/session.files?sessionId=${encodeURIComponent(s.sessionId)}&q=${encodeURIComponent(m.token)}`);
                    if (!res.ok || seq !== s.seq) return;
                    const body = await res.json();
                    if (s.cache.size > 200) s.cache.clear();
                    s.cache.set(m.token, body.files || []);
                    if (s.token === m.token) this._show(s, body.files || []);
                } catch { /* network hiccups just close the menu */ }
            }, 120);
        },
        _show: function (s, files) {
            if (files.length === 0) { this._hide(s); return; }
            s.matches = files;
            s.highlight = Math.min(s.highlight, files.length - 1);
            s.open = true;
            s.menu.style.display = "block";
            s.menu.innerHTML = files.map((f, i) =>
                `<button type="button" class="command-option${i === s.highlight ? " hl" : ""}" data-i="${i}">` +
                `<code>${f.path}</code><span class="command-desc">${f.isDir ? "dir" : this._size(f.size)}</span></button>`).join("");
            [...s.menu.querySelectorAll(".command-option")].forEach(btn => {
                btn.addEventListener("mousedown", (e) => {
                    e.preventDefault(); // keep textarea focus
                    this._pick(s, parseInt(btn.dataset.i, 10));
                });
            });
        },
        _size: function (n) {
            if (n < 1024) return n + " B";
            if (n < 1024 * 1024) return (n / 1024).toFixed(1) + " KB";
            return (n / (1024 * 1024)).toFixed(1) + " MB";
        },
        _pick: function (s, i) {
            const f = s.matches[i];
            if (!f) return;
            const caret = s.ta.selectionStart ?? s.ta.value.length;
            const v = s.ta.value;
            s.ta.value = v.slice(0, s.at) + "@" + f.path + " " + v.slice(caret);
            const next = s.at + f.path.length + 2;
            s.ta.setSelectionRange(next, next);
            this._hide(s);
            s.ta.dispatchEvent(new Event("input", { bubbles: true })); // keep the Blazor binder in sync
            s.ta.focus();
        },
        pick: function () {
            const s = this._s;
            if (!s || !s.open) return;
            this._pick(s, s.highlight);
        },
        _key: function (s, e) {
            if (e.key === "Escape" && s.open) { this._hide(s); return; }
            if (!s.open) return;
            if (e.key === "Enter" || e.key === "Tab") {
                // The menu owns Enter/Tab while open (pick instead of send); prevent the
                // newline insert that would otherwise race the server round-trip. Enter is
                // picked from the .NET side after the state poll (slash's contract); Tab
                // has no server round-trip, so it picks here.
                e.preventDefault();
                if (e.key === "Tab") this._pick(s, s.highlight);
            } else if (e.key === "ArrowDown") {
                e.preventDefault();
                s.highlight = Math.min(s.highlight + 1, s.matches.length - 1);
                this._show(s, s.matches);
            } else if (e.key === "ArrowUp") {
                e.preventDefault();
                s.highlight = Math.max(s.highlight - 1, 0);
                this._show(s, s.matches);
            }
        },
        _hide: function (s) {
            clearTimeout(s.timer);
            ++s.seq; // invalidate any in-flight fetch
            s.open = false;
            s.menu.style.display = "none";
            s.menu.innerHTML = "";
            s.matches = [];
            s.highlight = 0;
            s.at = -1;
        },
        state: function () {
            const s = this._s;
            return { open: !!(s && s.open && s.matches.length > 0) };
        }
    },
    planReview: {
        // Jump to a heading inside the review's scroll box. Matched by text, not index:
        // markdown can express a heading two ways (atx/setext) and only the renderer
        // knows which one became an <hN>.
        scrollToHeading: function (text) {
            const body = document.getElementById("plan-review-body");
            if (!body || !text) return;
            const want = String(text).trim().toLowerCase();
            let target = null;
            for (const h of body.querySelectorAll("h1, h2, h3, h4")) {
                const got = (h.textContent || "").trim().toLowerCase();
                if (got === want) { target = h; break; }
                if (!target && got.startsWith(want)) target = h;
            }
            if (target) target.scrollIntoView({ block: "start", behavior: "smooth" });
        }
    }
};
