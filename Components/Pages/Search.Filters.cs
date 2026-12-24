using Clayzor.Lib.DALC;
using Clayzor.Lib.Entities.Inventory;
using Clayzor.Lib.Entities.Stores;
using Clayzor.Lib.Web.Controls.Components.Form;
using Clayzor.Lib.Web.Controls.Components.Grid;
using Clayzor.Lib.Web.DBSelect.Stores;
using Kesco.App.Web.Stores.Services;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.SqlClient;

namespace Kesco.App.Web.Stores.Components.Pages;

public partial class Search
{
    private StoreSearchEditor _editor = new();
    private StoreQueryChoice[] _choices=[];
    private HashSet<string>? _visibility;
    private bool _expanded, _sorting, _catalogLoading;
    private string? _catalogIssue;
    private int _result;
    private string _description="";
    private ClayText? _input;
    private readonly ClayDropDownListOptions _modeOptions=new(){AdvanceFocusOnSelection=false,Label="Режим"};
    private readonly ClayDatePickerOptions _dayOptions=new(){Label="Дата",MinDate=new(1753,1,1)};
    private readonly ClayTextOptions _valueOptions=new(){Label="Значение",MaxLength=255};

    private static readonly (string Key,string Label)[] SortKeys=[
        ("ТипыСкладов.ТипСклада","Тип склада"),("МестоХранения","Место хранения"),
        ("Филиал","Отделение/Филиал"),("Склад","Название"),("IBAN","IBAN"),
        ("Ресурсы.РесурсРус","Ресурс/Валюта"),("Хранитель","Хранитель"),
        ("Распорядитель","Распорядитель"),("ПодразделениеРаспорядителя","Подразделение распорядителя"),
        ("Примечание","Примечание"),("От","Начало действия"),("По","Конец действия")];

    private void ResetEditor(DateOnly opened)
    {
        _editor.Dispose();
        _editor=new();
        _editor.Restore(_entry,opened);
        _visibility=null;
        _choices=[];
        _catalogIssue=null;
        _expanded=_sorting=_catalogLoading=false;
        _description="";
        _input=null;
        _result++;
    }

    private void InvalidateResult()
    {
        _revision++;
        _result++;
        _read?.Cancel();
        _loaded=_loading=_sorting=false;
        _issue=null;
        _description="";
        _rows=[];
        _total=0;
        _page=1;
    }

    private bool Current(StoreCriterion field) => _ready && !_disposed && !field.Locked &&
        _editor.Fields.Contains(field);

    private void Edit(StoreCriterion field,bool apply)
    {
        if(!Current(field)) return;
        if(field.Key=="Text") _text=field.Value;
        field.Applied=apply;
        field.Dirty=true;
        InvalidateResult();
        if(field.Key is "Manager" or "Keeper" or "Type")
        {
            foreach(var key in field.Key switch
            {
                "Manager"=>new[]{"MngrDpt","Agrmnt"},
                "Keeper"=>new[]{"Agrmnt"},
                _=>new[]{"Rsrc"}
            })
            {
                var child=_editor[key];
                if(child.Locked) continue;
                if(child.Selected.Count!=0)
                {
                    if(child.NeedsValue) child.Clear();
                    else
                    {
                        child.Selected.Clear();
                        child.Dirty=true;
                    }
                }
                RefreshPicker(child);
            }
        }
        if(field.Lookup!=null) RefreshPicker(field);
    }

    private void SetMode(StoreCriterion field,int mode)
    {
        if(!Current(field) || !field.Modes.Any(x=>x.Code==mode)) return;
        field.Mode=mode;
        if(!field.NeedsValue)
        {
            field.Value="";
            if(field.Key=="Text") _text="";
        }
        Edit(field,true);
    }

    private void ValueInput(StoreCriterion field,string? value)
    {
        if(!Current(field) || !field.NeedsValue) return;
        field.Value=value??"";
        Edit(field,field.Value.Length>0);
    }

    private void DayChanged(StoreCriterion field,DateTime? value)
    {
        if(!Current(field) || field.Mode==4) return;
        field.Day=value?.Date;
        field.InvalidDay=false;
        Edit(field,value!=null);
    }

    private async Task ToggleFilters()
    {
        if(!_ready) return;
        _expanded=!_expanded;
        _visibility=null;
        if(!_expanded) return;
        foreach(var field in _editor.Fields.Where(x=>x.Lookup!=null && !x.Locked && x.Source==null))
            RefreshPicker(field);
        if (_catalog?.Configured==true) await LoadChoicesAsync();
    }

    private async Task LoadChoicesAsync()
    {
        if(_catalog==null || !_ready || _catalogLoading) return;
        var editor=_editor;
        var revision=_revision;
        var query=editor["Query"];
        void Reject(string reason)
        {
            if(editor!=_editor || !_ready || _disposed) return;
            _catalogIssue=reason;
            // Более новый поиск сам проверяет свой набор на сервере.
            if(revision==_revision && query.Applied) InvalidateResult();
        }
        _catalogLoading=true;
        _catalogIssue=null;
        _choices=[];
        try
        {
            var actor=await Session.RequireAsync();
            var items=await _catalog.ChoicesAsync(actor,default);
            if(editor!=_editor || !_ready || _disposed) return;
            _choices=items;
            for(var i=0;i<query.Selected.Count;i++)
            {
                var id=query.Selected[i].Id;
                query.Selected[i]=new(){ Id=id, Name=items.FirstOrDefault(x=>x.Id==id)?.Caption??"#"+id };
            }
            if(query.Applied && query.Selected.Any(x=>!items.Any(item=>item.Id==x.Id)))
                Reject("Выбранное дополнительное условие недоступно.");
            else if(items.Length==0) _catalogIssue="Нет доступных дополнительных условий.";
        }
        catch(SqlException)
        {
            Reject("Не удалось загрузить дополнительные условия.");
        }
        catch(UnauthorizedAccessException) { if(editor==_editor) StopForIdentity(); }
        finally { if(editor==_editor) _catalogLoading=false; }
    }

    private void QueryChanged(StoreCriterion field,StoreQueryChoice item,bool selected)
    {
        if(!Current(field) || !_choices.Contains(item)) return;
        field.Selected.RemoveAll(x=>x.Id==item.Id);
        if(selected) field.Selected.Add(new(){Id=item.Id,Name=item.Caption});
        Edit(field,field.Selected.Count!=0);
    }

    private void RefreshPicker(StoreCriterion field)
    {
        var old=field.Source;
        field.Source=null;
        old?.Dispose();
        if(field.Lookup is not {} kind || !field.NeedsValue || field.Locked) return;
        var ids=field.Key switch
        {
            "MngrDpt"=>_editor["Manager"].Included,
            "Agrmnt"=>_editor["Manager"].Included.Concat(_editor["Keeper"].Included).Distinct().ToArray(),
            _=>[]
        };
        var roots=_editor["Type"].Selected.Where(x=>_editor["Type"].Included.Contains(x.Id)).ToArray();
        var scope=new StoreScope(kind,ids,field.Selected.Select(x=>x.Id).ToArray(),
            NoDependency:ids.Length==0 && kind is StoreCatalog.Department or StoreCatalog.Agreement or StoreCatalog.Resource);
        field.Source=new(scope,async (filter,text,id,take,token)=>
        {
            var actor=await Session.RequireAsync();
            if(kind==StoreCatalog.Resource && roots.Length>0)
            {
                var actual=new HashSet<int>();
                foreach(var type in roots)
                {
                    var item=type.Root.HasValue?type:(await StoreLookup.ReadAsync(Persons,null,actor,
                        new(StoreCatalog.Type,[],[]),"",type.Id,1,token)).SingleOrDefault();
                    if(item?.Root is not >0) throw new FormatException("Не определён корень ресурса для выбранного типа.");
                    actual.Add(item.Root.Value);
                }
                filter=filter with {Ids=actual.ToArray(),NoDependency=false};
            }
            return await StoreLookup.ReadAsync(Persons,Documents,actor,filter,text,id,take,token);
        });
    }

    private DbManager? Documents => Services.GetKeyedService<DbManager>("DS_doc");

    private void SelectItem(StoreCriterion field, StoreSelectDataSource source, StoreOption? option)
    {
        if(option==null || !Current(field) || field.Source!=source || !field.NeedsValue) return;
        if(field.Selected.Count>=500) { _issue="Можно выбрать не более 500 значений.";return; }
        if(field.Selected.All(x=>x.Id!=option.Id))
            field.Selected.Add(option with {Name=field.Key=="Stores"?option.FullName:option.DisplayName});
        Edit(field,true);
    }

    private void RemoveItem(StoreCriterion field,int id)
    {
        if(!Current(field)) return;
        field.Selected.RemoveAll(x=>x.Id==id);
        Edit(field,field.Selected.Count!=0 || !field.NeedsValue);
    }

    private async Task ClearFilters()
    {
        if(!_ready) return;
        _visibility=null;
        foreach(var field in _editor.Fields.Where(x=>!x.Locked))
        {
            if(field.Applied || field.Raw.Length!=0 || field.Dirty) field.Clear();
        }
        _text="";
        InvalidateResult();
        foreach(var field in _editor.Fields.Where(x=>x.Lookup!=null && !x.Locked)) RefreshPicker(field);
        if(_input!=null) await _input.FocusAsync();
    }

    private void Configure()
    {
        if(!_ready) return;
        _expanded=true;
        _visibility=_editor.Fields.Where(x=>x.Visible || x.Applied || x.Locked)
            .Select(x=>x.Key).ToHashSet();
    }

    private void Visibility(StoreCriterion field,bool show)
    {
        if(_visibility==null || !Current(field) || field.Applied || field.Key=="Text") return;
        if(show) _visibility.Add(field.Key);
        else _visibility.Remove(field.Key);
    }

    private async Task CloseSettings(bool apply)
    {
        if(_visibility==null || !_ready) return;
        if(apply)
        {
            foreach(var field in _editor.Fields)
                field.Visible=field.Applied || field.Locked || _visibility.Contains(field.Key);
            _editor.VisibilityEdited=true;
        }
        _visibility=null;
        _expanded=false;
        var editor=_editor;
        if(apply && _preferences is {} settings)
        {
            _saving=SaveVisibilityAsync(_saving,settings,editor);
            await _saving;
        }
        if(_ready && editor==_editor) await ToggleFilters();
    }

    private async Task SaveVisibilityAsync(Task previous,StorePreferenceSession settings,StoreSearchEditor editor)
    {
        await previous;
        if (!_ready || _disposed || settings!=_preferences || editor!=_editor) return;
        var value=string.Join(",",editor.Fields.Where(x=>x.Visible).Select(x=>x.Flag));
        settings.Edit("StoreSrchFields",value);
        try { await settings.PageCloseAsync(); }
        catch(UnauthorizedAccessException) { StopForIdentity(); }
        catch(SqlException)
        {
            if (_preferences==settings)
            {
                _preferences=null;
                _issue="Настройки могли сохраниться частично. Повторно откройте форму.";
            }
        }
    }

    private Task ApplySort(int result,string key)
    {
        if(!_ready || !_loaded || _loading || _result!=result || !SortKeys.Any(x=>x.Key==key)) return Task.CompletedTask;
        _editor.SortBy(key);
        return ReadAsync(1,_grid.PageSize);
    }

    private string SortLabel(string key,string label)
    {
        var items=_editor.Sort.Split(", ",StringSplitOptions.RemoveEmptyEntries);
        int n=Array.FindIndex(items,x=>x.StartsWith(key+" ",StringComparison.Ordinal));
        return n<0?label:$"{n+1}. {label} {(items[n].EndsWith(" DESC",StringComparison.Ordinal)?"↓":"↑")}";
    }

    private static string Caption(string? name,int? id)=>!string.IsNullOrEmpty(name)?name:id.HasValue?"#"+id:"";

    private async Task OpenPerson(StoreDirectoryRow row,int? id,int client)
    {
        if(!_ready || !_loaded || _loading || id is not >0 || !_rows.Contains(row)) return;
        var result=_result;
        Employee actor;
        try { actor=await Session.RequireAsync(); }
        catch(UnauthorizedAccessException) { StopForIdentity(); return; }
        if(result!=_result || !_loaded || _loading || actor!=Session.CurrentUser || !_rows.Contains(row)) return;
        if(Configuration["URI_person_form"] is not {Length:>0} address) return;
        var url=QueryHelpers.AddQueryString(address,"id",id.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        url=QueryHelpers.AddQueryString(url,"clid",client.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if(!await Windows.OpenAsync(url,$"persons-dossier-{id}",default) && result==_result)
            _issue="Не удалось открыть карточку лица.";
    }
}
