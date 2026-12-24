window.storesWindow=(()=>{
    let delivered=false;
    return {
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
