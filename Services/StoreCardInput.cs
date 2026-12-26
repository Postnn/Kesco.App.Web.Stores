using Clayzor.Lib.Entities.Stores;

namespace Kesco.App.Web.Stores.Services;

/// <summary>Только создание принимает предзаполнение из формы поиска.</summary>
public static class StoreCardInput
{
    internal static bool CanExport(string? root)=>Uri.TryCreate(root,UriKind.Absolute,out var uri) &&
        uri.Scheme is "http" or "https" && uri.UserInfo=="" && uri.Query=="" && uri.Fragment=="";

    /// <summary>Адрес экспорта для подтверждённого кода.</summary>
    public static string Export(string? root,StoreCard row)
    {
        if(row.Id<=0 || !CanExport(root))
            throw new FormatException("Не задан адрес экспорта 1С.");
        return new Uri(new Uri(root!.TrimEnd('/')+"/"),"1sdirectory.ashx?id="+row.Id+"&DirOU=2&Dir1S="+(row.Type>20?"14,66":"3")).AbsoluteUri;
    }

    /// <summary>Сначала проверяем id. Пустая конечная дата новой карточки наследует начало.</summary>
    public static StoreCard Create(Uri address)
    {
        var entry=StoreCardEntry.Parse(address);
        if(entry.Id.HasValue) throw new FormatException("Существующую запись необходимо прочитать.");
        var p=new StoreParameters(address);
        string? Read(string key)=>p.Resolve(key).Text;
        int? Code(string key,string? old=null)=>(Read(key)??(old==null?null:Read(old))) is {} text
            ? StoreParameters.Code(key,text,0):null;
        var unknown=Read("StoreAccountUnknown")=="1";
        return new(){Type=Code("StoreType"),Storage=Code("StoreStorage","StoreResidence"),
            Agreement=Code("StoreAgreement","StoreContract"),Department=Code("StoreManagerDepartm"),
            Manager=Code("StoreManager"),Keeper=Code("StoreKeeper"),Resource=Code("StoreResource"),
            Note=Read("StoreDescription"),Branch=Read("StoreDepartment"),Unknown=unknown,
            Name=unknown?"":Read("StoreName")??Read("Search"),Iban=unknown?"":Read("StoreIban"),
            Start=entry.From?.ToDateTime(TimeOnly.MinValue),End=(entry.To??entry.From)?.ToDateTime(TimeOnly.MinValue)};
    }
}
