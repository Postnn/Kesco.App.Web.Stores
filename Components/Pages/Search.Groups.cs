using Clayzor.Lib.Entities;
using Clayzor.Lib.Entities.Stores;
using Clayzor.Lib.Web.Controls.Components.Grid;
using Microsoft.Data.SqlClient;

namespace Kesco.App.Web.Stores.Components.Pages;

public partial class Search
{
    private StoreGroups? _groups;

    // Один загрузчик принадлежит одному снимку групп. SQL повторно проверяет права и условия.
    private sealed class StoreGroups(Search page, ClayDataQuery owner, List<GridGroupAgg> groups) : IClayGridDataLoader
    {
        private bool Current => page._groups==this && page._query==owner && !page._disposed &&
            page._ready && page._loaded && !page._loading;

        internal static List<GridGroupAgg> Aggregates(IEnumerable<GridGroupRow> rows)
        {
            // В общем дереве пустой ParentKey означает корень. Кодируем только ключи,
            // для параметров SQL оставляем исходные типы, включая NULL.
            var raw=new Dictionary<string,object?>();
            string Encode(object? value)
            {
                var key=System.Text.Json.JsonSerializer.Serialize(value);
                raw[key]=value;
                return key;
            }
            var result=ClayGroupingEngine.BuildAggregates(rows.Select(row=>new GridGroupRow
            {
                Cnt=row.Cnt, Keys=row.Keys.Select(x=>(object?)Encode(x)).ToList()
            }));
            foreach(var group in result)
            {
                group.RawKeys=group.KeyValues.Select(k=>raw[k]).ToList();
                group.KeyValues=group.RawKeys.Select(x=>x?.ToString()??"").ToList();
                group.DisplayValue=group.RawKeys[^1] switch { null=>"(нет значения)", ""=>"(пустая строка)", var x=>x.ToString()! };
            }
            return result;
        }

        /// <inheritdoc/>
        public Task OnQueryChangedAsync(ClayDataQuery query) => page.InvokeAsync(async ()=>
        {
            if(page._groups!=this || page._disposed) return;
            var load=page.PageAsync(query,page._result);
            page.StateHasChanged();
            await load;
            if(!page._disposed) page.StateHasChanged();
        });

        /// <inheritdoc/>
        public bool IsLevelFullyExpanded(int depth) =>
            groups.Any(x=>x.Depth==depth) && groups.Where(x=>x.Depth==depth).All(x=>owner.ExpandedGroups.Contains(x.FullKey));

        /// <inheritdoc/>
        public async Task ToggleLevelExpandedAsync(int depth)
        {
            if(!Current || depth<0 || depth>=owner.GroupColumns.Count) return;
            if(IsLevelFullyExpanded(depth))
                owner.ExpandedGroups.ExceptWith(groups.Where(x=>x.Depth==depth).Select(x=>x.FullKey));
            else owner.ExpandedGroups.UnionWith(groups.Where(x=>x.Depth<=depth).Select(x=>x.FullKey));
            await page.ReadAsync(1,page._grid.PageSize);
            if(!page._disposed) page.StateHasChanged();
        }

        /// <inheritdoc/>
        public async Task<Dictionary<string,HashSet<int>>> LoadGroupChildIdsAsync(
            IReadOnlyList<string> groupFullKeys,ClayDataQuery query)
        {
            var keys=groupFullKeys.ToHashSet();
            if(!Current || !owner.GroupColumns.SequenceEqual(query.GroupColumns)) return [];
            try
            {
                var actor=await page.Session.RequireAsync();
                if(!Current) return [];
                var filter=page._editor.Build(page._entry,page.EffectiveText);
                if(page._actual) filter=filter with { Valid=null };
                var (source,args,where)=await page.GridSourceAsync(actor,filter,
                    (Clayzor.Lib.Web.Controls.Components.Filter.ClayFilterGroupNode?)owner.CompositeFilter?.Clone(),default);
                var result=new Dictionary<string,HashSet<int>>();
                foreach(var group in groups.Where(x=>keys.Contains(x.FullKey)))
                {
                    if(!Current) return [];
                    var parameters=new Dapper.DynamicParameters(args);
                    var clause=ClayGroupingEngine.BuildGroupKeyWhere(owner.GroupColumns,group.RawKeys,"key",out var values);
                    foreach(var (name,value) in values) parameters.Add(name,value);
                    var sql=SQLQueries.StoreGridIds(source,ClayDataQuery.CombineWhere(where,clause)!);
                    result[group.FullKey]=(await page.Persons.QueryRequiredAsync<int>(sql,parameters,default)).ToHashSet();
                }
                if(await page.Session.RequireAsync()==actor && Current) return result;
            }
            catch(UnauthorizedAccessException){if(Current) page.StopForIdentity();}
            catch(Exception e) when(e is SqlException or FormatException)
            {
                if(Current) page._issue="Не удалось проверить состав группы. Повторите поиск.";
            }
            return [];
        }

        // Адаптер группировки не разрешает экспорт данных за пределы активной страницы.
        private Task<string> Unavailable()
        {
            if(Current)
            {
                page._issue="Выгрузка сгруппированного списка складов недоступна.";
                page.StateHasChanged();
            }
            return Task.FromCanceled<string>(new CancellationToken(true));
        }
        /// <inheritdoc/>
        public Task ExcelExportAsync(ExcelExportRequest request)=>Unavailable();
        /// <inheritdoc/>
        public Task<string> BuildPrintHtmlAsync(IReadOnlyList<ClayColumnMeta> columns,string title,string? filterDescription,string? groupDescription)=>Unavailable();
        /// <inheritdoc/>
        public Task<string> BuildPrintHtmlForCurrentPageAsync(IReadOnlyList<ClayColumnMeta> columns,string title,string? filterDescription,string? groupDescription)=>Unavailable();
        /// <inheritdoc/>
        public Task<string> BuildPrintHtmlForSelectedAsync(IReadOnlyList<ClayColumnMeta> columns,string title,IReadOnlyList<int> selectedIds,string? filterDescription,string? groupDescription)=>Unavailable();
        /// <inheritdoc/>
        public Task<DistinctValuesResult> LoadDistinctValuesAsync(string sqlName,ClayDataQuery query,int limit=100)=>Task.FromResult(new DistinctValuesResult());
    }
}
