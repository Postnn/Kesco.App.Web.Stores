using Clayzor.Lib.DALC;
using Clayzor.Lib.Entities.Inventory;
using Clayzor.Lib.Entities.Stores;
using Clayzor.Lib.Web.Controls.Components.Form;
using Clayzor.Lib.Web.Controls.Components.Grid;
using Clayzor.Lib.Web.Controls.Components.Filter;
using Kesco.App.Web.Stores.Services;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.SqlClient;

namespace Kesco.App.Web.Stores.Components.Pages;

public partial class Search
{
    private StoreSearchEditor _editor = new();
    private bool _catalogLoading;
    private string? _catalogIssue;
    private int _result;
    private object[] _gridRows=[];
    private void ResetEditor(DateOnly opened)
    {
        _editor=new();
        _editor.Restore(_entry,opened);
        _actual = _entry.Conditions.Any(x=>x.Key=="StoreActual" && x.Value.Text!=null);
        _query = new() { CompositeFilter = _actual ? ActualFilter(_entry.Filter.Valid) : null };
        _conditions=[];
        _catalogIssue=null;
        _catalogLoading=false;
        _gridRows=[];
        _result++;
    }

    private void InvalidateResult()
    {
        _revision++;
        _result++;
        _read?.Cancel();
        _loaded=_loading=false;
        _issue=null;
        _rows=[];
        _gridRows=[];
        _grid.ShowTotalWhenPagerHidden=false;
        _grid.EmptyText="";
        _total=0;
        _page=1;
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
        _conditions=[];
        try
        {
            var actor=await Session.RequireAsync();
            var items=await _catalog.ChoicesAsync(actor,default);
            if(editor!=_editor || !_ready || _disposed) return;
            _conditions=items.Select(x=>new ClayNamedCondition("Склады",x.Id,x.Caption)).ToArray();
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

    private void ClearFilters()
    {
        if(!_ready) return;
        foreach(var field in _editor.Fields.Where(x=>!x.Locked))
        {
            if(field.Applied || field.Raw.Length!=0 || field.Dirty) field.Clear();
        }
        _query=new();
        _text=_editor["Text"].Locked ? _entry.Search : "";
        InvalidateResult();
        _grid.InitialSearchText=_text;
        _gridKey++;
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
