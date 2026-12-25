using Clayzor.Lib.DALC;
using Clayzor.Lib.Entities.Inventory;
using Clayzor.Lib.Entities.Stores;
using Clayzor.Lib.Web.Controls.Components.Presence;

namespace Kesco.App.Web.Stores.Components.Pages;

public partial class StoreEditor
{
    private ClayPresenceTarget? _presence;

    private void BindPresence(int id,int actor)
    {
        if(id<=0 || actor<=0){_presence=null;return;}
        var key=ClayPresenceKey.Create("DS_person","store",id);
        if(_presence?.Key==key)return;
        var version=_version;
        bool Current()=>version==_version && !_done && _initial?.Id==id &&
            Session.CurrentUser?.Id==actor && _presence?.Key==key;
        _presence=new ClayPresenceTarget(key,async (principal,token)=>
        {
            if(!Current() || principal.Identity is not {IsAuthenticated:true,Name:{Length:>0} login})return null;
            var users=Services.GetRequiredKeyedService<DbManager>("DS_user");
            var current=await Employee.GetCurrentAsync(users,login,token);
            if(current?.Id!=actor || !Current())return null;
            try
            {
                await StoreCard.ReadAsync(Persons,current,id,token);
            }
            catch(UnauthorizedAccessException){return null;}
            // Право чтения не означает подтверждённое право на изменение.
            return Current()?new ClayPresenceAccess(current.Id,current.Name,ClayPresenceActivity.Viewing):null;
        });
    }
}
