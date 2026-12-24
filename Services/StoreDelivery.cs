using Clayzor.Lib.Web.Controls.Services;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.JSInterop;

namespace Kesco.App.Web.Stores.Services;

/// <summary>Один сеанс возврата на адрес формы. Диалог items подтверждает применение у родителя.</summary>
public sealed class StoreDelivery(IJSRuntime js,IConfiguration config)
{
    private bool _busy, _sent;
    private StoreReturnOptions? _options;
    private string? _callback;
    internal bool Selection=>_options!=null;

    internal void Bind(Uri address)
    {
        var p=new StoreParameters(address);
        var mode=StoreReturnOptions.Parse(p);
        if(!mode.RequiresReceiver) return;
        var origins=ClayReturnOrigins.For(config,"Stores")??[];
        if(mode.Items)
        {
            if(!mode.Selection || !Guid.TryParseExact(mode.RequestId,"N",out _) ||
                !ClayReturnOrigins.Allows(address,p.Read("returnOrigin"),origins) ||
                p.Read("returnAck") is not (null or "1") || mode.CallbackUrl!=null)
                throw new FormatException("Не подтверждён адрес окна выбора.");
        }
        else if(mode.Mvc!=0)
        {
            if(string.IsNullOrWhiteSpace(mode.CallbackUrl) || !Uri.TryCreate(address,mode.CallbackUrl,out var target) ||
                target.Scheme is not ("http" or "https") || target.UserInfo!="" ||
                !ClayReturnOrigins.Allows(address,target.GetLeftPart(UriPartial.Authority),origins))
                throw new FormatException("Недопустимый адрес возврата MVC.");
            _callback=target.AbsoluteUri;
        }
        else if(!mode.Selection || mode.RequestId!=null || mode.CallbackUrl!=null)
            throw new FormatException("Не задан способ возврата склада.");
        _options=mode;
    }

    internal async Task<bool> SendAsync(int id,string label,bool card)
    {
        if(_busy || _sent || _options is not {} mode || id<=0) return false;
        _busy=true;
        try
        {
            _sent=mode.Items
                ? await js.InvokeAsync<bool>("claySelectAdvancedSearch.returnValue",mode.RequestId,new[]{new{value=id,label}})
                : await js.InvokeAsync<bool>("storesWindow.send",_callback,card?(object)id.ToString():id,label,mode.Control,mode.MultiReturn);
            return _sent;
        }
        catch(JSException) { return false; }
        finally { _busy=false; }
    }

    internal static string CardUrl(string root,int clid,int id,StoreSearchEditor editor,int? kind)
    {
        var values=new Dictionary<string,string?>{["id"]=id.ToString(),["clid"]=clid.ToString(),["return"]="1"};
        if(id==0)
        {
            if(kind.HasValue) values["StoreKindType"]=kind.ToString();
            foreach(var key in new[]{"Type","Storage","Keeper","Manager","MngrDpt","Rsrc","Agrmnt"})
            {
                if(key=="Type" && kind.HasValue) continue;
                if(editor[key].Included is [var code] && code>0)
                    values["_Store"+(key switch {"MngrDpt"=>"ManagerDepartm","Rsrc"=>"Resource","Agrmnt"=>"Agreement",_=>key})]=code.ToString();
            }
            foreach(var key in new[]{"Name","Text","Iban","Dprt","Descr"})
            {
                var field=editor[key];
                if(!field.Applied || key=="Text" && editor["Name"].Applied) continue;
                if(field.Mode==10021) values["_StoreAccountUnknown"]="1";
                else if(field.NeedsValue && !string.IsNullOrWhiteSpace(field.Value))
                    values[key switch {"Text"=>"_Search","Dprt"=>"_StoreDepartment","Descr"=>"_StoreDescription",_=>"_Store"+key}]=field.Value;
            }
        }
        return QueryHelpers.AddQueryString(root+"Store",values);
    }
}
