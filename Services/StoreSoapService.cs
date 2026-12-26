using System.Globalization;
using System.ServiceModel;
using System.ServiceModel.Channels;
using Clayzor.Lib.DALC;
using Clayzor.Lib.Entities.Inventory;
using Clayzor.Lib.Entities.Stores;
using Microsoft.Data.SqlClient;

namespace Kesco.App.Web.Stores.Services;

/// <summary>Преобразование отказов Stores на выделенном SOAP-хосте без раскрытия технических деталей.</summary>
public sealed class StoreSoapFaults : SoapCore.Extensibility.IFaultExceptionTransformer
{
    /// <inheritdoc/>
    public Message ProvideFault(Exception exception,MessageVersion messageVersion,Message requestMessage,
        SoapCore.ConcurrentXmlNamespaceLookup xmlNamespaceLookup)
    {
        // Штатный FaultBodyWriter SoapCore 1.2.1.18 всегда пишет Sender для SOAP 1.2.
        var fault=exception as FaultException;
        var reason=fault?.Reason.ToString() switch
        {
            "Доступ запрещён." or "Неверные параметры поиска." or "Ошибка чтения справочника складов." => fault.Reason.ToString(),
            _=>"Операция недоступна."
        };
        var client=fault?.Code.Name is "Client" or "Sender";
        var code=messageVersion.Envelope==EnvelopeVersion.Soap12
            ? (client?"Sender":"Receiver") : (client?"Client":"Server");
        return Message.CreateMessage(messageVersion,new FaultCode(code),reason,null);
    }
}

/// <summary>Контракт V4. Регистрация только в изолированном тестовом хосте.</summary>
[ServiceContract(Name="srv",Namespace="http://tempuri.org/")]
public interface IStoreSoapService
{
    /// <summary>Количество, без выходного id.</summary>
    [OperationContract(Action="http://tempuri.org/Search")]
    Task<int> Search(int id,string? searchText,string? searchParams);
    /// <summary>IBAN и название.</summary>
    [OperationContract(Action="http://tempuri.org/GetCaption")]
    Task<string> GetCaption(int id);
    /// <summary>Кличка хранителя.</summary>
    [OperationContract(Action="http://tempuri.org/GetCaption_Keeper")]
    Task<string> GetCaption_Keeper(int id);
    /// <summary>Полная кличка и название.</summary>
    [OperationContract(Action="http://tempuri.org/GetCaption_Keeper1")]
    Task<string> GetCaption_Keeper1(int id);
    /// <summary>Четыре строки в порядке выходных параметров ASMX.</summary>
    [OperationContract(Action="http://tempuri.org/GetInfo")]
    void GetInfo(int id,out string storeKeeper,out string storeManager,out string storeType,out string storeResource);
}

/// <summary>Для каждой операции сотрудник устанавливается из HTTP и DS_user, как в Themes.</summary>
public sealed class StoreSoapService(IHttpContextAccessor accessor,[FromKeyedServices("DS_user")] DbManager users,
    DbManager persons) : IStoreSoapService
{
    private async Task<T> Execute<T>(Func<Employee,CancellationToken,Task<T>> action)
    {
        var http=accessor.HttpContext;
        var soap12=http?.Request.ContentType?.StartsWith("application/soap+xml",StringComparison.OrdinalIgnoreCase)==true;
        FaultException Fault(string message,bool server=false) => new(new FaultReason(message), new FaultCode(
            soap12 ? (server ? "Receiver" : "Sender") : (server ? "Server" : "Client")), null);
        if(http?.User.Identity is not {IsAuthenticated:true,Name:{Length:>0} login} || string.IsNullOrWhiteSpace(login))
            throw Fault("Доступ запрещён.");
        try
        {
            var token=http.RequestAborted;
            var actor=await Employee.GetCurrentWithRolesAsync(users,login,token);
            if(actor is not {Id:>0}) throw new UnauthorizedAccessException();
            return await action(actor,token);
        }
        catch(UnauthorizedAccessException){throw Fault("Доступ запрещён.");}
        catch(FormatException){throw Fault("Неверные параметры поиска.");}
        catch(SqlException){throw Fault("Ошибка чтения справочника складов.",true);}
        catch(Exception) when(!http.RequestAborted.IsCancellationRequested)
        {
            throw Fault("Операция недоступна.",true);
        }
    }

    /// <inheritdoc/>
    public Task<int> Search(int id,string? searchText,string? searchParams)=>Execute(async (actor,token)=>
        (await StoreSoapSearch.FindAsync(persons,actor,searchText,searchParams,
            accessor.HttpContext!.RequestServices.GetService<TimeProvider>()??TimeProvider.System,token)).Length);

    private Task<T> Read<T>(int id,Func<StoreSoapRow?,T> project)=>Execute(async (actor,token)=>
        project(await StoreSoapRow.ReadAsync(persons,actor,id,token)));

    private static string Caption(string? value,int id)=>value is null or "-1"?"#"+id.ToString(CultureInfo.InvariantCulture):value;

    /// <inheritdoc/>
    public Task<string> GetCaption(int id)=>Read(id,row=>Caption(row?.Caption,id));
    /// <inheritdoc/>
    public Task<string> GetCaption_Keeper(int id)=>Read(id,row=>Caption(row?.KeeperCaption,id));
    /// <inheritdoc/>
    public Task<string> GetCaption_Keeper1(int id)=>Read(id,row=>row?.VisibleKeeper==null?
        Caption(null,id):row.KeeperName+"--"+row.StoreName);
    private static string Code(int? id)=>id?.ToString(CultureInfo.InvariantCulture)??"";
    /// <inheritdoc/>
    public void GetInfo(int id,out string storeKeeper,out string storeManager,out string storeType,out string storeResource)
    {
        // Сигнатура ASMX с четырьмя out задаёт плоскую последовательность и в WSDL, и в ответе.
        var row=Read(id,value=>value).GetAwaiter().GetResult();
        storeKeeper=Code(row?.StoreKeeper);
        storeManager=Code(row?.StoreManager);
        storeType=Code(row?.StoreType);
        storeResource=Code(row?.StoreResource);
    }
}
