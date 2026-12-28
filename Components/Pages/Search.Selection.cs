using Microsoft.JSInterop;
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
        var returnRevision=search;
        await Js.InvokeVoidAsync("storesWindow.rememberTrigger",revision,row?.Id);
        if(revision!=_dialog || search!=_revision || _disposed || owner!=_delivery) return;
        await picker.OpenItemAsync<StoreOption,int?>(url,(id,label)=>new(){Id=id,Name=label},async (result,token)=>
        {
            if(applied || revision!=_dialog || search!=_revision || _disposed || owner!=_delivery || token.IsCancellationRequested ||
                result.Item is not {} item || row!=null && row.Id!=item.Id) return ClaySelectReturnDecision.Stale;
            bool Current()=>revision==_dialog && search==_revision && !_disposed && owner==_delivery && !token.IsCancellationRequested;
            try
            {
                var actor=await Session.RequireAsync();
                if(!Current()) return ClaySelectReturnDecision.Stale;
                if(owner.Selection)
                {
                    if(item.Id<=0 || _entry.Excluded.Contains(item.Id)) return ClaySelectReturnDecision.Rejected;
                    var filter=_entry.Filter;
                    if(filter.Store is {} ids && ids.Mode switch
                    {
                        1=>!ids.Ids.Contains(item.Id), 2=>ids.Ids.Contains(item.Id), 3=>false, _=>true
                    }) return ClaySelectReturnDecision.Rejected;
                    // Введённый текст — подсказка для создания, но прямые ограничения входа сохраняются.
                    filter=filter with { Store=new StoreList(1,[item.Id]), Text=null, Name=null, Iban=null,
                        Department=null, Description=null, Valid=_actual?null:filter.Valid };
                    var permitted=await StoreDirectoryRow.ReadSearchPageAsync(Persons,actor,1,1,_entry.Excluded,
                        _entry.Kind,_entry.Types,token,filter,_catalog);
                    if(!Current() || await Session.RequireAsync()!=actor || !Current()) return ClaySelectReturnDecision.Stale;
                    if(permitted is not [var visible] || visible.Id!=item.Id) return ClaySelectReturnDecision.Rejected;
                }
            }
            catch(UnauthorizedAccessException)
            {
                if(Current()) await InvokeAsync(()=>{StopForIdentity();StateHasChanged();});
                return ClaySelectReturnDecision.Stale;
            }
            catch(Exception ex) when(ex is Microsoft.Data.SqlClient.SqlException or FormatException)
            {
                return ClaySelectReturnDecision.Rejected;
            }
            applied=true;
            if(owner.Selection)
            {
                if(!await owner.SendAsync(item.Id,item.Name??"",false)) return ClaySelectReturnDecision.Indeterminate;
            }
            else
            {
                await InvokeAsync(async ()=>
                {
                    var refresh=ReadAsync(1,_grid.PageSize);
                    returnRevision=_revision;
                    await refresh;
                    StateHasChanged();
                });
                if(!_loaded || _disposed || owner!=_delivery || revision!=_dialog) return ClaySelectReturnDecision.Indeterminate;
            }
            return ClaySelectReturnDecision.Accepted;
        });
        if(!_disposed && owner==_delivery && revision==_dialog && returnRevision==_revision)
        {
            try { await Js.InvokeVoidAsync("storesWindow.restoreTrigger",revision); }
            catch(Microsoft.JSInterop.JSDisconnectedException) { }
        }
    }
}
