using System.Globalization;
using Clayzor.Lib.Entities.Stores;
using Clayzor.Lib.Web.Controls.Components.Select;
using Clayzor.Lib.Web.DBSelect.Stores;

namespace Kesco.App.Web.Stores.Services;

internal sealed record StoreMode(int Code,string Label);

/// <summary>Состояние отдельного поля. Границы URL принадлежат входу, а не флажку на форме.</summary>
internal sealed class StoreCriterion(string key,string label,int initialMode,StoreCatalog? lookup=null,int? clid=null)
{
    internal string Key => key;
    internal string Label => label;
    internal string Parameter => "StoreSrch"+key;
    internal string Flag => key=="Query" ? key : StoreConditions.Fields[key];
    internal StoreCatalog? Lookup => lookup;
    internal int? Client => clid;
    internal bool Applied, Locked, Dirty, Visible;
    private readonly int _defaultMode=initialMode;
    internal int Mode=initialMode;
    internal string Value="";
    internal DateTime? Day;
    internal bool InvalidDay;
    internal List<StoreOption> Selected=[];
    internal StoreSelectDataSource? Source;
    internal readonly ClaySelectOptions Options=new() { Label=label, Placeholder="Добавить", AutoSelectExactMatch=false,
        AdvanceFocusOnSelection=false, Clearable=false };

    internal bool NeedsValue => key switch
    {
        "Valid"=>Mode!=4, "Query"=>true, _ when lookup!=null=>Mode<=2, _=>Mode<23
    };

    internal int[] Included => Applied && Mode==1 ? Selected.Select(x=>x.Id).ToArray() : [];

    private static readonly StoreMode[] ListModes=[new(1,"Входит"),new(2,"Не входит"),new(3,"Задано"),new(4,"Не задано")];
    private static readonly StoreMode[] Dates=[new(0,"Действует"),new(1,"Не действует"),new(2,"Не действовал до"),
        new(3,"Не действует после"),new(4,"Без дат")];
    private static readonly StoreMode[] Words=[
        new(11,"Все слова"),new(12,"Не все слова"),new(13,"Слова по порядку"),new(14,"Не по порядку"),
        new(15,"Любое слово"),new(16,"Ни одного слова"),new(17,"Начала слов"),new(18,"Не начинаются"),
        new(19,"Окончания слов"),new(20,"Не заканчиваются"),new(21,"Совпадает"),new(22,"Не совпадает"),
        new(23,"Пусто"),new(24,"Не пусто")];
    private static readonly StoreMode[] NameModes=[..Words,new(10021,"Номер неизвестен")];
    internal StoreMode[] Modes => key switch
    {
        "Valid"=>Dates,"Query"=>[],"Name"=>NameModes,"Stores"=>ListModes[..2],_=>lookup!=null?ListModes:Words
    };

    internal string Raw => key switch
    {
        "Valid"=>Day?.ToString("dd.MM.yyyy",CultureInfo.InvariantCulture)??"",
        "Query"=>string.Join(",",Selected.Select(x=>x.Id)),
        _ when lookup!=null=>string.Join(",",Selected.Select(x=>x.Id)),
        _=>Value
    };

    internal string Describe()
    {
        var mode=Modes.FirstOrDefault(x=>x.Code==Mode)?.Label;
        var value=Selected.Count>0 ? string.Join(", ",Selected.Select(x=>x.Name)) : Raw;
        if (key=="Valid" && Day==null && Mode!=4) value="дата очищена, без ограничения";
        return string.Join(" — ",new[]{Label,mode,NeedsValue?value:null}.Where(x=>!string.IsNullOrEmpty(x)));
    }

    internal void Clear()
    {
        Applied=false;
        Dirty=true;
        Mode=_defaultMode;
        Day=null;
        InvalidDay=false;
        Value="";
        Selected.Clear();
    }
}

internal sealed class StoreSearchEditor : IDisposable
{
    internal readonly StoreCriterion[] Fields=[
        new("Text","Общий поиск",11),
        new("Stores","Склады",1,StoreCatalog.Store,75),
        new("Valid","Срок действия",0),
        new("Type","Тип склада",1,StoreCatalog.Type),
        new("Storage","Место хранения",1,StoreCatalog.Storage,26),
        new("Name","Название / счёт",11),
        new("Iban","IBAN",11),
        new("Keeper","Хранитель / банк",1,StoreCatalog.Keeper,15),
        new("Manager","Распорядитель",1,StoreCatalog.Keeper,16),
        new("MngrDpt","Подразделение распорядителя",1,StoreCatalog.Department),
        new("Agrmnt","Договор",1,StoreCatalog.Agreement),
        new("Rsrc","Ресурс / валюта",1,StoreCatalog.Resource,17),
        new("Dprt","Отделение / филиал",11),
        new("Descr","Примечание",11),
        new("Query","Дополнительные условия",1,null,75)
    ];
    internal StoreCriterion this[string key]=>Fields.Single(x=>x.Key==key);
    internal string Sort="";
    internal bool SortEdited,VisibilityEdited;

    internal void Restore(StoreSearchEntry entry,DateOnly opened)
    {
        var f=entry.Filter;
        Sort=f.Sort;
        var visible=entry.Conditions.FirstOrDefault(x=>x.Key=="StoreSrchFields")?.Value.Text?
            .Split([',',' '],StringSplitOptions.RemoveEmptyEntries);
        foreach(var field in Fields)
        {
            var value=entry.Conditions.FirstOrDefault(x=>x.Key==field.Parameter ||
                (StoreConditions.Legacy.TryGetValue(field.Key,out var old) && x.Key==old));
            var mode=entry.Conditions.FirstOrDefault(x=>x.Key==field.Parameter+"Mode");
            field.Locked=(value?.Value.Fixed==true || mode?.Value.Fixed==true) && field.Key!="Text";
            field.Value=value?.Value.Text??"";
            if(int.TryParse(mode?.Value.Text,out var stored) && field.Modes.Any(x=>x.Code==stored))
                field.Mode=stored;
            field.Visible=visible==null || visible.Contains(field.Flag,StringComparer.OrdinalIgnoreCase) || field.Key=="Text";
        }
        void Text(string key,StoreText? text)
        {
            if(text==null) return;
            var field=this[key];
            field.Applied=true;
            field.Value=text.Value;
            field.Mode=text.Mode;
        }
        void List(string key,StoreList? list)
        {
            var field=this[key];
            field.Applied=list!=null;
            if(list!=null) field.Mode=list.Mode;
            int[] ids=list?.Ids??[];
            if(list==null && field.Value.Length!=0)
            {
                try { ids=key=="Type"?StoreSearchEntry.ParseTypes(field.Value):StoreParameters.Codes(key,field.Value); }
                catch(FormatException) { return; } // Не включать повреждённый выключенный список.
            }
            field.Selected=ids.Select(id=>new StoreOption{Id=id,Name="#"+id}).ToList();
        }
        Text("Text",f.Text); Text("Name",f.Name); Text("Iban",f.Iban);
        Text("Dprt",f.Department); Text("Descr",f.Description);
        List("Stores",f.Store); List("Type",f.Type); List("Storage",f.Storage);
        List("Manager",f.Manager); List("Keeper",f.Keeper); List("MngrDpt",f.ManagerDepartment);
        List("Agrmnt",f.Agreement); List("Rsrc",f.Resource);
        List("Query",f.Query==null?null:new StoreList(1,f.Query));
        if(entry.Types.Length>0 || entry.Kind.HasValue)
        {
            var type=this["Type"];
            type.Locked=true;
            type.Applied=true;
            type.Mode=1;
            type.Selected=entry.Types.Select(id=>new StoreOption{Id=id,Name="#"+id}).ToList();
            type.Value=entry.Kind.HasValue?"группа "+entry.Kind:"";
        }
        var date=this["Valid"];
        var raw=entry.Conditions.FirstOrDefault(x=>x.Key=="StoreSrchValid")?.Value.Text;
        // Выключенное поле не входит в Filter. Отсутствие означает день открытия, пустая строка — очистку.
        if(raw==null) date.Day=opened.ToDateTime(TimeOnly.MinValue);
        else if(raw.Length!=0)
        {
            if(DateTime.TryParseExact(raw,["yyyyMMdd","dd.MM.yyyy"],CultureInfo.InvariantCulture,DateTimeStyles.None,out var day))
                date.Day=day;
            else date.InvalidDay=true;
        }
        if(f.Valid!=null)
        {
            date.Applied=true;
            date.Mode=f.Valid.Mode;
            if(date.Mode!=4) date.Day=f.Valid.Day?.ToDateTime(TimeOnly.MinValue);
            date.Locked|=entry.Conditions.Any(x=>x.Key=="StoreActual" && x.Value.Fixed);
        }
        this["Name"].Locked|=entry.Conditions.Any(x=>x.Key=="StoreNoName" && x.Value.Fixed);
    }

    internal StoreFilter Build(StoreSearchEntry entry,StoreText? text)
    {
        var f=entry.Filter;
        StoreList? List(string key,StoreList? original)
        {
            var field=this[key];
            if(!field.Dirty || field.Locked) return original;
            if(!field.Applied) return null;
            if(field.NeedsValue && field.Selected.Count==0)
                throw new FormatException("Не выбрано значение поля «"+field.Label+"».");
            return new(field.Mode,field.Selected.Select(x=>x.Id).ToArray());
        }
        StoreText? Text(string key,StoreText? original)
        {
            var field=this[key];
            if(!field.Dirty || field.Locked) return original;
            if(!field.Applied) return null;
            if(field.NeedsValue && string.IsNullOrWhiteSpace(field.Value))
                throw new FormatException("Введите значение поля «"+field.Label+"».");
            return new(field.Mode,field.NeedsValue?field.Value:"");
        }
        var d=this["Valid"];
        if(d.Applied && d.NeedsValue && d.InvalidDay) throw new FormatException("Недопустимая дата срока действия.");
        var valid=!d.Dirty || d.Locked?f.Valid:!d.Applied?null:
            new StoreValidity(d.Mode,d.Mode!=4 && d.Day.HasValue?DateOnly.FromDateTime(d.Day.Value):null);
        var query=this["Query"];
        var ids=query.Locked || !query.Dirty?f.Query:query.Applied?query.Included:null;
        if(ids is {Length:0}) throw new FormatException("Выберите дополнительное условие.");
        return new(text,List("Stores",f.Store),valid,List("Type",f.Type),List("Storage",f.Storage),
            Text("Name",f.Name),Text("Iban",f.Iban),List("Keeper",f.Keeper),List("Manager",f.Manager),
            List("MngrDpt",f.ManagerDepartment),List("Rsrc",f.Resource),List("Agrmnt",f.Agreement),
            Text("Dprt",f.Department),Text("Descr",f.Description),ids,Sort);
    }

    internal void SortBy(string key)
    {
        var keys=Sort.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).ToList();
        var reverse=keys.Contains(key+" ASC");
        keys.RemoveAll(x=>x.StartsWith(key+" ",StringComparison.Ordinal));
        keys.Insert(0,key+(reverse?" DESC":" ASC"));
        Sort=StorePreferenceSession.Sort(string.Join(", ",keys));
        SortEdited=true;
    }

    internal string Description()
    {
        var fields=Fields.Where(x=>x.Applied).Select(x=>x.Describe()).ToArray();
        return fields.Length==0?"Все доступные склады":string.Join(" • ",fields);
    }

    public void Dispose()
    {
        foreach(var field in Fields) field.Source?.Dispose();
    }
}
