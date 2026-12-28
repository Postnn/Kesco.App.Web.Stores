window.storesWindow=(()=>{
    let delivered=false;
    let pending;
    return {
        rememberTrigger(revision, id) {
            pending?.stop();
            const selector = id ? '[data-store-edit-id="' + id + '"]' : '.clay-grid-service-add';
            const find = () => document.querySelector('#stores-search ' + selector);
            const original = find();
            const address = location.href;
            const events = new AbortController();
            const stop = () => {
                events.abort();
                if (pending?.revision === revision) pending = null;
            };
            // Любое новое действие пользователя на странице имеет приоритет.
            for (const name of ["pointerdown","keydown","pagehide"])
                window.addEventListener(name,stop,{capture:true,signal:events.signal});
            pending = {revision,stop,restore(){
                const restore = () => requestAnimationFrame(() => {
                    if (events.signal.aborted || !document.hasFocus() || (!id && original?.isConnected)) return;
                    const trigger=find();
                    const active=document.activeElement;
                    if (location.href===address && !document.querySelector(".mud-dialog") &&
                        (active===document.body || active===original)) {
                        const field=trigger && !trigger.disabled && trigger.getClientRects().length
                            ? trigger : document.querySelector("#stores-search .clay-grid-search input");
                        field?.focus({preventScroll:true});
                    }
                    stop();
                });
                window.addEventListener("focus",restore,{signal:events.signal});
                // ClayButton пересоздаёт узел плюса при завершении его OnClick.
                if (!id && original?.isConnected) {
                    const observer=new MutationObserver(()=>{
                        if (!original.isConnected) { observer.disconnect(); restore(); }
                    });
                    observer.observe(document.body,{subtree:true,childList:true});
                    events.signal.addEventListener("abort",()=>observer.disconnect(),{once:true});
                }
                if (id || !original?.isConnected) restore();
            }};
        },
        restoreTrigger(revision) {
            if(pending?.revision===revision) pending.restore();
        },
        pendingInput(root, start, end) {
            if (!root?.isConnected) return true;
            const inputs = root.querySelectorAll(".store-dates input:not([type=hidden])");
            return inputs.length !== 2 || inputs[0].value !== start || inputs[1].value !== end ||
                Array.from(root.querySelectorAll("[data-clay-synced-text]")).some(e => e.value !== e.dataset.claySyncedText);
        },
        focusSearch() {
            const field=document.querySelector("#stores-search .clay-grid-search input");
            if (!field) return;
            if (document.activeElement===document.body) field.focus({preventScroll:true});
            // При наличии поля номера страницы Enter должен отправлять только запрос поиска.
            field.addEventListener("keydown", event => {
                if (event.key!=="Enter" || event.isComposing) return;
                event.preventDefault();
                // Изменённый текст ClayGrid отправит сам после паузы.
                if (!event.repeat && field.form && field.value===(field.form.dataset.search ?? ""))
                    field.form.requestSubmit();
            });
        },
        send(callback,value,label,control,multiReturn) {
            if(delivered || !window.opener || window.opener.closed) return false;
            if(callback) {
                const form=document.createElement("form");
                form.method="post";
                form.action=callback;
                const fields={value:escape(JSON.stringify([{value,label}])),escaped:"1",control,multiReturn};
                for(const [name,text] of Object.entries(fields)){
                    const input=document.createElement("input");
                    input.type="hidden"; input.name=name; input.value=text??"";
                    form.append(input);
                }
                document.body.append(form);
                delivered=true;
                form.submit();
            } else {
                if(!document.referrer || new URL(document.referrer).origin!==location.origin) return false;
                for(const pair of ["DlgRez=1","RetVal="+value,"ParentAction=0"])
                    document.cookie=pair+"; path=/; SameSite=Lax";
                window.returnValue=value;
                delivered=true;
                window.close();
            }
            return true;
        },
        close(){window.close();}
    };
})();
