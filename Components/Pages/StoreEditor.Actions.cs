using System.Text.Json;
using Clayzor.Lib.Entities.Stores;
using Clayzor.Lib.Web.Controls.Services;
using Kesco.App.Web.Stores.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Kesco.App.Web.Stores.Components.Pages;

public partial class StoreEditor
{
    private StoreReport[] _reports=[];
    private HashSet<int> _selected=[];
    private bool _saving,_unknown,_cancel,_done;
    private bool _sending;
    private bool InputLocked=>_sending || _done;
    private StoreDelivery? _return;
    private ClayDraftRegistration? _draft;
    private Task _draftWrite=Task.CompletedTask;
    private sealed record Snapshot(StoreCard Card,int[] Reports,StoreCard? Original=null,int[]? Visible=null,int[]? Included=null);
    private Snapshot? _conflictingDraft;
    private bool Writable=>_conflictingDraft==null && !_refreshing && Services.GetService<IStoreWriteAccess>()!=null && !_unknown && !_done;
    private bool ReportsDirty=>!_selected.SetEquals(_reports.Where(x=>x.Included).Select(x=>x.Id));

    private void SelectReport(StoreReport report,bool on)
    {
        if(InputLocked || _conflictingDraft!=null || _refreshing || !_reports.Any(x=>ReferenceEquals(x,report))) return;
        if(on) _selected.Add(report.Id);else _selected.Remove(report.Id);
        _edit++;
    }

    private async Task RebindDraftAsync(int user,bool restore)
    {
        if(_card==null || Services.GetService<ClayDraftService>() is not {IsEnabled:true} service) return;
        var version=_version;
        var edit=_edit;
        var registration=await service.RegisterHandleAsync("Stores.Card",_card.Id==0?"new-"+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(_address!))):_card.Id.ToString(),user.ToString(),1);
        if(version!=_version){await registration.DisposeAsync();return;}
        _draft=registration;
        if(restore && edit==_edit && registration.Restore is {HasDraft:true,TypedState:{Length:>0} text} &&
            JsonSerializer.Deserialize<Snapshot>(text) is {} draft && draft.Card.Id==_card.Id)
        {
            // Черновик без версии (в том числе старой схемы) не даёт разрешения на запись поверх новой базы.
            _card=draft.Card;
            if(draft.Original!=_initial || draft.Visible==null || draft.Included==null ||
                !draft.Visible.ToHashSet().SetEquals(_reports.Select(x=>x.Id)) ||
                !draft.Included.ToHashSet().SetEquals(_selected))
            {
                _conflictingDraft=draft;
                return;
            }
            _selected=draft.Reports.Intersect(draft.Visible).ToHashSet();
        }
    }

    private int? _registerUser;
    private long _draftEdit=-1;
    /// <inheritdoc/>
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if(_registerUser is {} user)
        {
            _registerUser=null;
            try
            {
                await RebindDraftAsync(user,true);
                _draftEdit=_edit;
                if(_draft!=null) StateHasChanged();
            }
            catch(Exception){_unknown=true;_error="Черновик недоступен. Команды записи заблокированы.";StateHasChanged();}
            return;
        }
        if(_card==null || _draft==null || _draftEdit==_edit || _done || _saving) return;
        _draftEdit=_edit;
        var owner=_draft;
        // Даже после правок в конфликтующем окне не подменяем старую базу свежей.
        var snapshot=_conflictingDraft is {} conflict ? conflict with{Card=_card} :
            new Snapshot(_card,_selected.ToArray(),_initial,_reports.Select(x=>x.Id).ToArray(),
                _reports.Where(x=>x.Included).Select(x=>x.Id).ToArray());
        var state=Dirty || _conflictingDraft!=null ? JsonSerializer.Serialize(snapshot) : "";
        async Task Persist(Task previous)
        {
            await previous;
            if(owner!=_draft) return;
            // Discard завершает регистрацию. При сбросе оставляем редактор действующим.
            await owner.SaveTypedAsync(state);
        }
        _draftWrite=Persist(_draftWrite);
        await _draftWrite;
    }

    private async Task CloseAsync()
    {
        if(_saving || _done) return;
        _done=true;
        _presence=null;
        await _draftWrite;
        if(_draft!=null) await _draft.DiscardAsync();
        await Services.GetRequiredService<IJSRuntime>().InvokeVoidAsync("storesWindow.close");
    }

    private async Task ResetAsync()
    {
        if(_saving || _unknown || _card==null) return;
        var version=_version;
        var edit=_edit;
        _saving=true;
        try
        {
            var actor=await Session.RequireAsync();
            var fresh=_card.Id>0?await StoreCard.ReadAsync(Persons,actor,_card.Id,default):_initial!;
            var type=fresh.Type is >0?(await StoreLookup.ReadAsync(Persons,null,actor,new(StoreCatalog.Type,[],[]),"",fresh.Type,1,default)).SingleOrDefault():null;
            var reports=await StoreWrite.ReportsAsync(Persons,fresh,default);
            if(version!=_version || edit!=_edit) return;
            _reportVersion++;
            _refreshing=false;
            _root=type?.Root;
            _reports=reports;
            _selected=reports.Where(x=>x.Included).Select(x=>x.Id).ToHashSet();
            _conflictingDraft=null;
            _card=_initial=fresh;
            BindPresence(fresh.Id,actor.Id);
            _edit++;
            _cancel=false;
            _error=null;
        }
        catch(Exception)
        {
            if(version==_version)
            {
                _presence=null;
                _error="Не удалось перечитать склад. Изменения сохранены в форме.";
            }
        }
        finally {_saving=false;}
    }

    private async Task SaveAsync(bool close,bool export=false)
    {
        if(_conflictingDraft!=null || _saving || _refreshing || _done || _unknown || _card==null || _initial==null || export && _card.Id==0) return;
        var version=_version;
        var edit=_edit;
        var input=_card;
        var reports=_reports;
        var selected=_selected.ToArray();
        _saving=true;
        _error=null;
        try
        {
            if(_fields!=null)
            {
                await _fields.ValidateAsync();
                if(!_fields.IsValid) throw new FormatException("Исправьте ошибки ввода перед отправкой.");
            }
            var actor=await Session.RequireAsync();
            if(version!=_version || edit!=_edit) return;
            if(Dirty || input.Id==0)
            {
                if(Services.GetService<IStoreWriteAccess>() is not {} access)
                    throw new FormatException("Не подтверждён контракт записи складов.");
                if(_draft!=null) await _draft.EnsureCommandAllowedAsync();
                if(version!=_version || edit!=_edit) return;
                if(input.Agreement is >0)
                {
                    var docs=Services.GetKeyedService<Clayzor.Lib.DALC.DbManager>("DS_doc");
                    if(docs==null || !(await StoreLookup.ReadAsync(Persons,docs,actor,AgreementScope(input),"",input.Agreement,1,default)).Any())
                        throw new FormatException("Договор недоступен для текущего типа или сторон.");
                    var roles=await StoreAgreement.ReadAsync(docs,input.Agreement.Value,default);
                    if(roles.Other || roles.First.HasValue && roles.First!=input.Keeper ||
                        roles.Second.HasValue && roles.Second!=input.Manager)
                        throw new FormatException("Участники договора изменились.");
                    if(version!=_version || edit!=_edit) return;
                }
                var saved=await StoreWrite.SaveAsync(Persons,access,actor,_initial,input,reports,
                    reports.Length==0?null:selected,default);
                if(version!=_version) return;
                _initial=saved;
                BindPresence(saved.Id,actor.Id);
                // Обновление панели могло завершиться во время Apply. Подтверждаем только отправленную разницу.
                var accepted=reports.Where(x=>x.Included!=selected.Contains(x.Id)).ToDictionary(x=>x.Id,x=>!x.Included);
                _reports=_reports.Select(x=>accepted.TryGetValue(x.Id,out var included)?x with{Included=included}:x).ToArray();
                _card=edit==_edit?saved:_card with{Id=saved.Id,Editor=saved.Editor,Stamp=saved.Stamp};
                if(input.Id==0)
                {
                    _address=Nav.GetUriWithQueryParameter("id",saved.Id);
                    Nav.NavigateTo(_address,replace:true);
                }
                await _draftWrite;
                if(_draft is {} previous)
                {
                    if(input.Id==0)
                    {
                        _draft=null;
                        await previous.DiscardAsync();
                        await RebindDraftAsync(actor.Id,false);
                    }
                    if(edit==_edit && _draft!=null) await _draft.SaveTypedAsync("");
                    else _draftEdit=-1;
                }
            }
            if(version!=_version || edit!=_edit || _card==null) return;
            if(export)
            {
                var url=StoreCardInput.Export(Services.GetRequiredService<IConfiguration>()["URI_export"],_card);
                if(!await Services.GetRequiredService<ClayFormWindowService>().OpenAsync(url,"store-export",default))
                    _error="Окно экспорта заблокировано.";
            }
            if(close)
            {
                // Apply остаётся редактируемым. До окончательного ACK блокируем DOM и уже отправленные события.
                _sending=true;
                StateHasChanged();
                var delivered=_return?.Selection!=true || await _return.SendAsync(_card.Id,_card.Caption,true);
                if(version!=_version || edit!=_edit) return;
                if(!delivered)
                {
                    _error="Склад сохранён. Получатель не подтвердил возврат. Повторите только возврат.";
                    return;
                }
                _done=true;
                _presence=null;
                if(_draft!=null) await _draft.DiscardAsync();
                if(_return?.Selection!=true) await Services.GetRequiredService<IJSRuntime>().InvokeVoidAsync("storesWindow.close");
            }
        }
        catch(StoreCommitUnknownException ex){_unknown=true;_error=ex.Message;}
        catch(FormatException ex){_error=ex.Message;}
        catch(InvalidOperationException){_error="Не удалось выполнить команду. Проверьте, не изменились ли данные или права.";}
        catch(Exception){_error="Не удалось выполнить команду. Проверьте доступ и состояние записи.";}
        finally {_sending=false;_saving=false;}
    }
}
