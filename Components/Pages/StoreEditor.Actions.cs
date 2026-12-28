using Clayzor.Lib.Web.Controls.Components.Form;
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
    private bool _saving,_unknown,_done;
    private bool _sending,_pendingReturn;
    private bool InputLocked=>_sending || _done;
    private StoreDelivery? _return;
    private ClayDraftRegistration? _draft;
    private Task _draftWrite=Task.CompletedTask;
    private sealed record Snapshot(StoreCard Card,int[] Reports,StoreCard? Original=null,int[]? Visible=null,int[]? Included=null);
    private Snapshot? _conflictingDraft;
    private bool _cleanupPending,_rebindPending,_returnAfterCleanup;
    private bool Writable=>!_cleanupPending && _conflictingDraft==null && !_refreshing && !_unknown && !_done;
    private bool ReportsDirty=>!_selected.SetEquals(_reports.Where(x=>x.Included).Select(x=>x.Id));

    private void SelectReport(StoreReport report,bool on)
    {
        if(InputLocked || _conflictingDraft!=null || _refreshing || !_reports.Any(x=>ReferenceEquals(x,report))) return;
        _validationAttempt=0;
        if(on) _selected.Add(report.Id);else _selected.Remove(report.Id);
        _edit++;
    }

    private async Task RebindDraftAsync(int user,bool restore)
    {
        if(_card==null || Services.GetService<ClayDraftService>() is not {IsEnabled:true} service) return;
        var version=_version;
        var edit=_edit;
        var input=_inputRevision;
        var registration=await service.RegisterHandleAsync("Stores.Card",_card.Id==0?"new-"+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(_address!))):_card.Id.ToString(),user.ToString(),1,"#"+DraftRootId);
        if(version!=_version){await registration.DisposeAsync();return;}
        _draft=registration;
        if(restore && edit==_edit && input==_inputRevision && registration.Restore is {HasDraft:true,TypedState:{Length:>0} text} &&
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
            var version=_version;
            var edit=_edit;
            try
            {
                await RebindDraftAsync(user,true);
                if(version!=_version || _draft==null) return;
                // Ввод во время регистрации ещё не записан. Следующий рендер сохранит его.
                _draftEdit=edit;
                StateHasChanged();
            }
            catch(Exception)
            {
                if(version!=_version) return;
                _unknown=true;
                _error="Черновик недоступен. Команды записи заблокированы.";
                StateHasChanged();
            }
            return;
        }
        if(_cleanupPending || _card==null || _draft==null || _draftEdit==_edit || _done || _saving) return;
        _draftEdit=_edit;
        var owner=_draft;
        var generation=_version;
        // Даже после правок в конфликтующем окне не подменяем старую базу свежей.
        var snapshot=_conflictingDraft is {} conflict ? conflict with{Card=_card} :
            new Snapshot(_card,_selected.ToArray(),_initial,_reports.Select(x=>x.Id).ToArray(),
                _reports.Where(x=>x.Included).Select(x=>x.Id).ToArray());
        var state=Dirty || _conflictingDraft!=null ? JsonSerializer.Serialize(snapshot) : "";
        async Task Persist(Task previous)
        {
            try
            {
                await previous;
                if(generation!=_version || owner!=_draft) return;
                // Discard завершает регистрацию. При сбросе оставляем редактор действующим.
                await owner.SaveTypedAsync(state);
            }
            catch(Exception ex) when((generation!=_version || owner!=_draft) &&
                ex is JSException or OperationCanceledException or InvalidOperationException)
            {
                // Регистрация освобождена при переходе. Не переносим её отказ на следующую карточку.
            }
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

    private ElementReference _editorRoot;
    private StoreField? _departmentField,_agreementField;
    private bool PendingChoice => new[]{_typeField,_storageField,_keeperField,_managerField,
        _resourceField,_departmentField,_agreementField}.Any(control=>control?.Pending==true);

    // MudForm.Errors обновляется после blur. Команда должна учитывать и ещё не принятый текст.
    private ValueTask<bool> PendingInputAsync(StoreCard row) =>
        Services.GetRequiredService<IJSRuntime>().InvokeAsync<bool>("storesWindow.pendingInput", _editorRoot,
            row.Start?.ToString(_fromOptions.DateFormat)??"",row.End?.ToString(_throughOptions.DateFormat)??"");

    private int _validationAttempt;
    private StoreField? _typeField,_storageField,_keeperField,_managerField,_resourceField;
    private ClayTextBox? _nameField;

    private IEnumerable<(string Label,StoreField? Field)> MissingFields(StoreCard row)
    {
        var bank=StoreRules.Bank(row.Type);
        if (row.Type is not >0) yield return ("Тип склада",_typeField);
        if (StoreRules.Warehouse(row.Type) && row.Storage is not >0)
            yield return ("Место хранения",_storageField);
        if (!row.Unknown && string.IsNullOrWhiteSpace(row.Name) && (row.Type!=2 || string.IsNullOrWhiteSpace(row.Iban)))
            yield return (row.Type==2 ? "Номер счёта или IBAN" : bank ? "Номер счёта" : "Название",null);
        if (row.Keeper is not >0) yield return (bank ? "Банк" : "Хранитель",_keeperField);
        if (row.Manager is not >0) yield return ("Распорядитель",_managerField);
        if (row.Resource is not >0) yield return (bank || row.Type is 11 or 12 ? "Валюта" : "Ресурс",_resourceField);
    }

    private void RefreshFieldNotifications()
    {
        RefreshNotifications();
        _validationAttempt=0;
        Services.GetRequiredService<MudBlazor.ISnackbar>().Add("Уведомления обновлены. Ввод сохранён в форме.",MudBlazor.Severity.Info);
    }

    private long _reload;
    private async Task<ClayEditorState?> ReadEditorStateAsync()
    {
        if (_saving || _done || _card==null) return null;
        var version=_version;
        var edit=_edit;
        var draft=_draft;
        var inputRevision=_inputRevision;
        try
        {
            await _draftWrite;
            var state=draft==null ? null : await draft.ReadEditorCloseStateAsync();
            if(version!=_version || _card==null) return null;
            var pending=await PendingInputAsync(_card);
            var raw=state?.HasRaw==true && (await draft!.ReadEditorScopeAsync("main")).HasRaw;
            if (version!=_version || edit!=_edit || inputRevision!=_inputRevision || draft!=_draft || _saving || _done) return null;
            return new(Dirty || _lateInput || pending || raw || PendingChoice || _conflictingDraft!=null ||
                _fields?.Errors.Length>0 || _unknown,version,edit,state?.Revision,_inputRevision);
        }
        catch (Exception)
        {
            if (version==_version && edit==_edit)
            {
                _error="Не удалось проверить ввод. Данные в форме сохранены.";
                StateHasChanged();
            }
            return null;
        }
    }

    private async Task ResetAsync()
    {
        if(_saving || _cleanupPending || _unknown || _card==null) return;
        var version=_version;
        var edit=_edit;
        var inputRevision=_inputRevision;
        _saving=true;
        try
        {
            var registration=_draft;
            var state=registration==null ? null : await registration.ReadEditorCloseStateAsync();
            if(version!=_version || edit!=_edit || inputRevision!=_inputRevision || _done) return;
            var actor=await Session.RequireAsync();
            var fresh=_card.Id>0?await StoreCard.ReadAsync(Persons,actor,_card.Id,default):_initial!;
            var type=fresh.Type is >0?(await StoreLookup.ReadAsync(Persons,null,actor,new(StoreCatalog.Type,[],[]),"",fresh.Type,1,default)).SingleOrDefault():null;
            var reports=await StoreWrite.ReportsAsync(Persons,fresh,default);
            if(version!=_version || edit!=_edit || inputRevision!=_inputRevision || _done) return;
            if (await Session.RequireAsync()!=actor || version!=_version || edit!=_edit || inputRevision!=_inputRevision || _done) return;
            // После явного сброса предыдущие события ввода не принадлежат новому снимку.
            // Проверка ревизии в JS не даст удалить правку, введённую во время чтения.
            if(registration!=null && state?.HasRaw==true)
            {
                var revision=state.Revision;
                foreach(var scope in new[]{"store-period","store-select"})
                {
                    if(!await registration.ReplaceNestedEditorScopeAsync(scope,revision,"",false)) return;
                    revision++;
                }
                if(!await registration.ReplaceEditorScopeAsync("main",revision,"")) return;
            }
            if(version!=_version || edit!=_edit || inputRevision!=_inputRevision || _done) return;
            _reportVersion++;
            _refreshing=false;
            _root=type?.Root;
            _reports=reports;
            _selected=reports.Where(x=>x.Included).Select(x=>x.Id).ToHashSet();
            _conflictingDraft=null;
            _lateInput=false;
            _card=_initial=fresh;
            _validationAttempt=0;
            _reload++;
            RefreshNotifications();
            BindPresence(fresh.Id,actor.Id);
            _edit++;
            _error=null;
            Services.GetRequiredService<MudBlazor.ISnackbar>().Add("Карточка обновлена.",MudBlazor.Severity.Info);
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

    private async Task CommitAsync(bool close)
    {
        if(!await SaveAsync(close)) return;
        if(close) await CompleteAsync();
        else await ResetAsync();
    }

    private async Task<bool> SaveAsync(bool close=false)
    {
        if(!Dirty || _cleanupPending || _conflictingDraft!=null || _saving || _refreshing || _done || _unknown || _card==null || _initial==null) return false;
        var version=_version;
        var edit=_edit;
        var inputRevision=_inputRevision;
        bool Unchanged()=>version==_version && edit==_edit && inputRevision==_inputRevision;
        var input=_card;
        var reports=_reports;
        var selected=_selected.ToArray();
        _saving=true;
        StateHasChanged();
        _error=null;
        try
        {
            if(PendingChoice || await PendingInputAsync(input))
                throw new FormatException("Завершите ввод даты или выбор значения.");
            if(!Unchanged()) return false;
            if (MissingFields(input).FirstOrDefault() is { Label:not null } first)
            {
                _validationAttempt++;
                StateHasChanged();
                if (first.Field!=null) await first.Field.FocusAsync();
                else if (_nameField!=null) await _nameField.FocusAsync();
                return false;
            }
            _validationAttempt=0;
            if(_fields!=null)
            {
                await _fields.ValidateAsync();
                if(!_fields.IsValid) throw new FormatException("Исправьте ошибки ввода перед отправкой.");
            }
            var actor=await Session.RequireAsync();
            if(!Unchanged()) return false;
            if(Dirty || input.Id==0)
            {
                if(_draft!=null) await _draft.EnsureCommandAllowedAsync();
                if(!Unchanged()) return false;
                if(input.Agreement is >0)
                {
                    var docs=Services.GetKeyedService<Clayzor.Lib.DALC.DbManager>("DS_doc");
                    if(docs==null || !(await StoreLookup.ReadAsync(Persons,docs,actor,AgreementScope(input),"",input.Agreement,1,default)).Any())
                        throw new FormatException("Договор недоступен для текущего типа или сторон.");
                    var roles=await StoreAgreement.ReadAsync(docs,input.Agreement.Value,default);
                    if(roles.Other || roles.First.HasValue && roles.First!=input.Keeper ||
                        roles.Second.HasValue && roles.Second!=input.Manager)
                        throw new FormatException("Участники договора изменились.");
                    if(!Unchanged()) return false;
                }
                var saved=await StoreWrite.SaveCardAsync(Persons,actor,_initial,input,_root,reports,
                    reports.Length==0?null:selected,default);
                if(version!=_version) return false;
                _pendingReturn=false;
                _lateInput=false;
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
                _rebindPending=input.Id==0 && _draft!=null;
                try
                {
                    await _draftWrite;
                    if(version!=_version) return false;
                    await FinishDraftAsync(actor.Id,version,edit,inputRevision);
                }
                catch(Exception)
                {
                    if(version!=_version) return false;
                    _draftWrite=Task.CompletedTask;
                    _cleanupPending=true;
                    _lateInput=edit==_edit && inputRevision!=_inputRevision;
                    _returnAfterCleanup=close && _return?.Selection==true && !_lateInput && !Dirty;
                    _error="Склад сохранён. Не удалось завершить очистку черновика. Повторите только очистку.";
                    return false;
                }
            }
            if(!Unchanged() || _card==null)
            {
                if(version==_version && edit==_edit)
                {
                    _lateInput=true;
                    _error="Склад сохранён. Завершите новый ввод перед продолжением.";
                }
                return false;
            }
            return true;
        }
        catch(StoreCommitUnknownException ex){_unknown=true;_error=ex.Message;}
        catch(FormatException ex){_error=ex.Message;}
        catch(InvalidOperationException){_error="Не удалось выполнить команду. Проверьте, не изменились ли данные или права.";}
        catch(Exception){_error="Не удалось выполнить команду. Проверьте доступ и состояние записи.";}
        finally { _saving=false; StateHasChanged(); }
        return false;
    }

    private async Task FinishDraftAsync(int actor,long version,long edit,long input)
    {
        if(_rebindPending)
        {
            if(_draft is {} previous)
            {
                // Убираем сохранённый снимок до одноразового discard. После потери ACK
                // клиентская регистрация уже закрыта и больше не принимает команды.
                await previous.SaveTypedAsync("");
                if(version!=_version) return;
                await previous.DiscardScopeAsync("main");
                if(version!=_version) return;
                _draft=null;
                try { await previous.DiscardAsync(); }
                catch
                {
                    try { await previous.ReleaseAsync(); }
                    catch(JSException) { /* JS уже освободил регистрацию. */ }
                    throw;
                }
            }
            if(version!=_version) return;
            await RebindDraftAsync(actor,false);
            if(version!=_version) return;
            _rebindPending=false;
        }
        if(_draft==null) return;
        if(edit==_edit && input==_inputRevision && !Dirty) await _draft.SaveTypedAsync("");
        else _draftEdit=-1;
    }

    private async Task RetryCleanupAsync()
    {
        if(!_cleanupPending || _saving || _card==null) return;
        var version=_version;
        _saving=true;
        try
        {
            var actor=await Session.RequireAsync();
            if(version!=_version)return;
            await FinishDraftAsync(actor.Id,version,_edit,_inputRevision);
            if(version!=_version)return;
            _cleanupPending=false;
            _pendingReturn=_returnAfterCleanup && !Dirty && !_lateInput;
            _error=null;
        }
        catch(Exception)
        {
            if(version==_version)_error="Склад сохранён. Повторная очистка черновика не удалась.";
        }
        finally { _saving=false; }
    }

    private async Task ExportAsync()
    {
        if (!StoreCardInput.CanExport(ExportRoot) || _cleanupPending || _card is not {Id:>0} || _saving || _unknown || _done || _conflictingDraft!=null) return;
        try
        {
            if (Dirty && !await SaveAsync()) return;
            var url=StoreCardInput.Export(ExportRoot,_card);
            if(!await Services.GetRequiredService<ClayFormWindowService>().OpenAsync(url,"store-export",default))
                _error="Окно экспорта заблокировано.";
        }
        catch (Exception) { _error="Не удалось открыть экспорт в 1С."; }
    }

    private async Task CompleteAsync()
    {
        if (_card==null || Dirty || _done || _unknown || _saving) return;
        var version=_version;
        var edit=_edit;
        var inputRevision=_inputRevision;
        _saving=true;
        try
        {
            _sending=true;
            StateHasChanged();
            var delivered=_return?.Selection!=true || await _return.SendAsync(_card.Id,_card.Caption,true);
            if(version!=_version || edit!=_edit || inputRevision!=_inputRevision) return;
            if(!delivered)
            {
                _pendingReturn=true;
                _error="Склад сохранён. Получатель не подтвердил возврат. Повторите только возврат.";
                return;
            }
            _pendingReturn=false;
            _done=true;
            _presence=null;
            if(_draft!=null) await _draft.DiscardAsync();
            if(_return?.Selection!=true) await Services.GetRequiredService<IJSRuntime>().InvokeVoidAsync("storesWindow.close");
        }
        catch (Exception) { _error="Склад сохранён. Не удалось завершить возврат."; }
        finally { _sending=false; _saving=false; }
    }
}
