using System.Globalization;
using System.ServiceModel;
using Clayzor.Lib.DALC;
using Clayzor.Lib.Entities.Inventory;
using Clayzor.Lib.Entities.Stores;
using Microsoft.Data.SqlClient;

namespace Kesco.App.Web.Stores.Services;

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
        if(http?.User.Identity is not {IsAuthenticated:true,Name:{Length:>0} login} || string.IsNullOrWhiteSpace(login))
            throw new FaultException("Доступ запрещён.");
        try
        {
            var token=http.RequestAborted;
            var actor=await Employee.GetCurrentWithRolesAsync(users,login,token);
            if(actor is not {Id:>0}) throw new UnauthorizedAccessException();
            return await action(actor,token);
        }
        catch(UnauthorizedAccessException){throw new FaultException("Доступ запрещён.");}
        catch(FormatException){throw new FaultException("Неверные параметры поиска.");}
        catch(NotSupportedException){throw new FaultException("Условие storeactual не поддерживается до решения D5.");}
        catch(SqlException){throw new FaultException("Ошибка чтения справочника складов.");}
        catch(Exception) when(!http.RequestAborted.IsCancellationRequested)
        {
            throw new FaultException("Операция недоступна.");
        }
    }

    /// <inheritdoc/>
    public Task<int> Search(int id,string? searchText,string? searchParams)=>Execute(async (actor,token)=>
        (await StoreSoapSearch.FindAsync(persons,actor,searchText,searchParams,token)).Length);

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
