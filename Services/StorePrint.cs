using Clayzor.Lib.Entities.Stores;
using Microsoft.AspNetCore.WebUtilities;
using System.Globalization;

namespace Kesco.App.Web.Stores.Services;

/// <summary>Состояние девяти флагов формы реквизитов и проверка выбора перед печатью.</summary>
public sealed class StorePrint(StoreRequisites source)
{
    internal static readonly string[] Fields=["isName","isInn","isOgrn","isKpp","isAddress"];
    internal static readonly string[] Labels=["Название","ИНН","ОГРН","КПП","Юридический адрес"];
    private readonly HashSet<string> _enabled=[];
    /// <summary>Язык представления.</summary>
    public bool English {get;set;}
    /// <summary>Выбранная группа счетов, 2 включает также тип 3.</summary>
    public int Kind {get;private set;}
    /// <summary>Валюта расчётов.</summary>
    public int? Currency {get;private set;}
    /// <summary>Код выбранного счёта.</summary>
    public int? Account {get;private set;}
    /// <summary>Запрошена первая подпись.</summary>
    public bool Sign {get;private set;}
    /// <summary>Выбранный подписант.</summary>
    public int? Signer {get;set;}
    /// <summary>Данные текущего поля на выбранном языке.</summary>
    public string? Text(string key)=>Text(source.Person,key);
    private string? Text(RequisitePerson p,string key)=>key switch
    {
        "isName"=>English?p.En:p.Ru,"isInn"=>p.Inn,"isOgrn"=>p.Ogrn,
        "isKpp"=>p.Kpp,"isAddress"=>English?p.AddrEn:p.Addr,_=>null
    };
    /// <summary>Флаг печати реквизита.</summary>
    public bool Has(string field)=>_enabled.Contains(field);
    /// <summary>Выбор доступного поля.</summary>
    public void Toggle(string field,bool enabled)
    {
        if(enabled && !string.IsNullOrWhiteSpace(Text(field))) _enabled.Add(field);
        else _enabled.Remove(field);
    }
    private static bool Matches(int kind,RequisiteAccount account)=>kind==2?account.Kind is 2 or 3:
        kind is 1 or 8 && account.Kind==kind && account.Currency==183;
    /// <summary>Проверенные варианты для вида счёта.</summary>
    public IEnumerable<RequisiteAccount> Accounts(int kind)=>source.Accounts.Where(x=>Matches(kind,x));
    /// <summary>Одна строка на валюту.</summary>
    public IEnumerable<RequisiteAccount> Currencies=>Accounts(2).DistinctBy(x=>x.Currency);
    /// <summary>Кандидаты ограничены даже при отсутствии валют.</summary>
    public IEnumerable<RequisiteAccount> Candidates=>Accounts(Kind).Where(x=>Kind!=2 || Currency==null || x.Currency==Currency);
    /// <summary>Смена вида сбрасывает предыдущий счёт.</summary>
    public void Choose(int kind)
    {
        Kind=kind;
        Currency=null;
        if(kind==2 && Currencies.Count()==1) Currency=Currencies.Single().Currency;
        Account=null;
        if(Candidates.Count()==1) Select(Candidates.Single().Id);
    }
    /// <summary>Смена валюты с удалением старого ID.</summary>
    public void ChangeCurrency(int? value)
    {
        if(Kind!=2) return;
        Currency=value;
        Account=value!=null && Candidates.Count()==1?Candidates.Single().Id:null;
    }
    /// <summary>Выбор по коду строго в пределах подсказки.</summary>
    public void Select(int? id)
    {
        var item=Candidates.SingleOrDefault(x=>x.Id==id);
        Account=item?.Id;
        if(Kind==2 && item!=null) Currency=item.Currency;
    }
    /// <summary>Снятие флага уничтожает старую подпись.</summary>
    public void Signature(bool enabled)
    {
        Sign=enabled;
        Signer=enabled && source.Signers.Length==1?source.Signers[0].Id:null;
    }
    /// <summary>Без изменения языка.</summary>
    public void Clear(){_enabled.Clear();Choose(0);Signature(false);}

    /// <summary>Строит адрес только по повторно полученным реквизитам.</summary>
    public string Url(StoreRequisites fresh,string? root,DateTime time)
    {
        if(fresh.Person.Id!=source.Person.Id) throw new FormatException("Сменилось лицо.");
        if(_enabled.Count==0 && !Sign && Kind==0) throw new FormatException("Выберите реквизиты.");
        var args=new Dictionary<string,string?>{["personId"]=source.Person.Id.ToString(),["lang"]=English?"en":"ru",
            ["DT"]=time.ToString("HHmmss",CultureInfo.InvariantCulture),["rc:parameters"]="false",["rs:ClearSession"]="true"};
        foreach(var field in _enabled)
        {
            if(string.IsNullOrWhiteSpace(Text(fresh.Person,field)) || Text(fresh.Person,field)!=Text(field))
                throw new FormatException("Реквизиты изменились или отсутствуют на выбранном языке.");
            args[field]="1";
        }
        if(Kind!=0)
        {
            if(Kind==2 && Currency==null) throw new FormatException("Выберите валюту.");
            var account=Candidates.SingleOrDefault(x=>x.Id==Account);
            if(account==null || !fresh.Accounts.Contains(account) || account.Manager!=source.Person.Id || account.Bank<=0)
                throw new FormatException("Выберите доступный счёт.");
            args["storeVal"]=account.Id.ToString();
            args["isRS"]=Kind==2?"0":"1";
        }
        if(Sign)
        {
            if(Signer is not >0 || source.Signers.Where(x=>x.Id==Signer).ToArray() is not [var selected] ||
                fresh.Signers.Where(x=>x.Id==Signer).ToArray() is not [var current] || current!=selected)
                throw new FormatException("Выберите действующего подписанта.");
            args["sign1"]=Signer.ToString();
        }
        if(!Uri.TryCreate(root,UriKind.Absolute,out var address) || address.Scheme is not ("http" or "https") ||
            address.UserInfo!="" || address.Query!="" || address.Fragment!="") throw new FormatException("Не задан URI_Report.");
        return QueryHelpers.AddQueryString(address.AbsoluteUri.TrimEnd('/')+"?/Persons/PersonRequisites",args);
    }
}
