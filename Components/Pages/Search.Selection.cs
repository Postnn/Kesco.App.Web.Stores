using Clayzor.Lib.Entities.Stores;
using Clayzor.Lib.Web.Controls.Components.Select;
using Clayzor.Lib.Web.Controls.Services;
using Kesco.App.Web.Stores.Services;

namespace Kesco.App.Web.Stores.Components.Pages;

public partial class Search
{
    private StoreDelivery? _delivery;
    private int _dialog;

    private async Task ChooseAsync(StoreDirectoryRow row)
    {
        if(!_ready || !_loaded || _loading || !_rows.Contains(row) || _delivery==null) return;
        var owner=_delivery;
        try { await Session.RequireAsync(); }
        catch(UnauthorizedAccessException){ StopForIdentity();return; }
        if(_delivery!=owner || !_rows.Contains(row) || !_loaded || _loading || _disposed) return;
        var label=string.Join("/",new[]{row.Name,row.Iban}.Where(x=>!string.IsNullOrWhiteSpace(x)));
        if(!await owner.SendAsync(row.Id,label,false) && owner==_delivery)
            _issue="Окно не подтвердило выбор склада.";
    }

    private async Task CardAsync(StoreDirectoryRow? row)
    {
        if(!_ready || _delivery is not {} owner || _loading || row!=null && (!_loaded || !_rows.Contains(row))) return;
        var revision=++_dialog;
        var search=_revision;
        var url=StoreDelivery.CardUrl(Navigation.BaseUri,_entry.ClientId,row?.Id??0,_editor,_entry.Kind);
        var picker=Services.GetRequiredService<ClaySelectAdvancedSearchService>();
        var applied=false;
        await picker.OpenItemAsync<StoreOption,int?>(url,(id,label)=>new(){Id=id,Name=label},async (result,token)=>
        {
            if(applied || revision!=_dialog || search!=_revision || _disposed || owner!=_delivery || token.IsCancellationRequested ||
                result.Item is not {} item || row!=null && row.Id!=item.Id) return ClaySelectReturnDecision.Stale;
            applied=true;
            if(owner.Selection)
            {
                if(!await owner.SendAsync(item.Id,item.Name??"",false)) return ClaySelectReturnDecision.Indeterminate;
            }
            else await InvokeAsync(async ()=>{await ReadAsync(1,_grid.PageSize);StateHasChanged();});
            return ClaySelectReturnDecision.Accepted;
        });
    }
}
