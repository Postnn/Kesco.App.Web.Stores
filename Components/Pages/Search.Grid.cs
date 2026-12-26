using Clayzor.Lib.Entities;
using Clayzor.Lib.Entities.Inventory;
using Clayzor.Lib.Entities.Stores;
using Clayzor.Lib.Web.Controls.Components.Filter;
using Clayzor.Lib.Web.Controls.Components.Grid;
using Dapper;

namespace Kesco.App.Web.Stores.Components.Pages;

public partial class Search
{
    private ClayDataQuery _query = new();
    private bool _actual;
    private ClayNamedCondition[] _conditions = [];
    // Статический ClayGrid ожидает IDetailRow с ключом Entity для режима выбора.
    private sealed class GridDetail(StoreDirectoryRow row) : Entity, IDetailRow
    {
        internal StoreDirectoryRow Store => row;
        object IDetailRow.Item => this;
        /// <inheritdoc/>
        public override int Id { get; set; } = row.Id;
        /// <inheritdoc/>
        protected override string SelectSql => throw new NotSupportedException();
        /// <inheritdoc/>
        protected override string InsertSql => throw new NotSupportedException();
        /// <inheritdoc/>
        protected override string UpdateSql => throw new NotSupportedException();
        /// <inheritdoc/>
        protected override string DeleteSql => throw new NotSupportedException();
    }

    private static StoreDirectoryRow Row(object item) => ((GridDetail)item).Store;
    private static readonly HashSet<string> Columns = [
        "TypeName","Storage","Branch","Name","Iban","Resource","Keeper","Manager",
        "ManagerDepartment","Note","ValidFrom","ValidThrough","AgreementId","Id"
    ];

    private static ClayFilterGroupNode ActualFilter(StoreValidity? validity)
    {
        if (validity?.Day is not {} day) throw new FormatException("Не задана дата действия склада.");
        var inactive = validity.Mode == 1;
        ColumnFilter Bound(string column, ColumnFilterOperator op) => new()
        {
            Column = column, Source = ClayFilterSource.CompositeDialog,
            Operator = op, Value = day.ToDateTime(TimeOnly.MinValue)
        };
        IClayFilterNode Limit(ColumnFilter bound) => inactive ? bound : new ClayFilterGroupNode
        {
            Logic = LogicalOperator.Or,
            Nodes = [bound, new ColumnFilter { Column = bound.Column, Operator = ColumnFilterOperator.IsNull,
                Source = ClayFilterSource.CompositeDialog }]
        };
        // В выдаче ValidThrough уже равно До минус один день.
        return new()
        {
            Nodes = [new ClayFilterGroupNode
            {
                Logic = inactive ? LogicalOperator.Or : LogicalOperator.And,
                Nodes = [
                    Limit(Bound("ValidFrom",inactive ? ColumnFilterOperator.GreaterThan : ColumnFilterOperator.LessThanOrEqual)),
                    Limit(Bound("ValidThrough",inactive ? ColumnFilterOperator.LessThan : ColumnFilterOperator.GreaterThanOrEqual))
                ]
            }]
        };
    }

    private Task ToggleGroupAsync(GroupHeaderRow header,int generation)
    {
        if (!_loaded || generation!=_result || !_rows.Contains(header)) return Task.CompletedTask;
        if (!_query.ExpandedGroups.Add(header.FullKey)) _query.ExpandedGroups.Remove(header.FullKey);
        return ReadAsync(_page,_grid.PageSize);
    }

    private async Task<(object[] Items,int Total)> LoadGridAsync(Employee actor, StoreFilter filter, int page,
        int size, CancellationToken token)
    {
        var query=_query;
        if (page<1 || size is <1 or >999 || query.GroupColumns.Any(x=>!Columns.Contains(x)) ||
            query.SortColumns.Any(x=>!Columns.Contains(x.Column))) throw new FormatException("Неверные параметры таблицы.");
        if (query.CompositeFilter is not { Nodes.Count: >0 } && query.SortColumns.Count==0 && query.GroupColumns.Count==0)
        {
            var rows=await StoreDirectoryRow.ReadSearchPageAsync(Persons,actor,page,size,_entry.Excluded,
                _entry.Kind,_entry.Types,token,filter,_catalog);
            return (rows,rows.FirstOrDefault()?.Total ?? 0);
        }

        var (source,args,where)=await GridSourceAsync(actor,filter,(ClayFilterGroupNode?)query.CompositeFilter?.Clone(),token);
        var order=query.BuildOrderBy("Name, Id",Columns);
        if (query.SortColumns.Count>0 && !query.SortColumns.Any(x=>x.Column=="Id") && !query.GroupColumns.Contains("Id"))
            order+=", Id";
        if (query.GroupColumns.Count==0)
        {
            args.Add("Start",(long)(page-1)*size+1);
            args.Add("Finish",(long)page*size);
            var rows=await Persons.QueryRequiredAsync<StoreDirectoryRow>(SQLQueries.StoreGridPage(source,where,order),args,token);
            var items=rows.ToArray();
            return (items,items.FirstOrDefault()?.Total ?? 0);
        }

        var groups=query.GroupColumns;
        var expanded=new HashSet<string>(query.ExpandedGroups);
        var aggregate=ClayGroupingEngine.BuildGroupAggregateSql(source,groups,where,query.SortColumns);
        var data=await Persons.QueryRequiredAsync<object>(aggregate,args,token);
        token.ThrowIfCancellationRequested();
        var keys=data.Select(x=>ClayGroupRowMapper.MapRow((IReadOnlyDictionary<string,object?>)x,groups.Count));
        var tree=ClayGroupingEngine.BuildTree(ClayGroupingEngine.BuildAggregates(keys));
        ClayGroupingEngine.ComputeParentCounts(tree);
        var total=tree.Sum(node=>ClayGroupingEngine.ComputeEffectiveRows(node,expanded));
        var layout=new List<GridLayoutItem>();
        int current=1;
        ClayGroupingEngine.WalkTree(tree,expanded,(page-1)*size+1,page*size,ref current,layout);
        var result=new List<object>();
        foreach (var item in layout)
        {
            if (item.Header!=null) result.Add(item.Header);
            if (!item.HasDetailRange) continue;
            token.ThrowIfCancellationRequested();
            var detail=new DynamicParameters(args);
            var key=ClayGroupingEngine.BuildGroupKeyWhere(groups,item.Aggregate!.RawKeys,"key",out var values);
            foreach (var (name,value) in values) detail.Add(name,value);
            detail.Add("__start",item.DetailStart);
            detail.Add("__end",item.DetailEnd);
            var sql=ClayGroupingEngine.BuildDetailPageSql(source,ClayDataQuery.CombineWhere(where,key),order);
            result.AddRange(await Persons.QueryRequiredAsync<StoreDirectoryRow>(sql+" ORDER BY _drn",detail,token));
        }
        return (result.ToArray(),total);
    }

    private async Task<(string Source,DynamicParameters Args,string? Where)> GridSourceAsync(Employee actor,
        StoreFilter filter, ClayFilterGroupNode? root, CancellationToken token)
    {
        var args=new DynamicParameters();
        var catalog=_catalog;
        var source=await StoreDirectoryRow.GridSourceAsync(actor,_entry.Excluded,_entry.Kind,_entry.Types,
            token,filter,catalog,args);
        token.ThrowIfCancellationRequested();

        static IEnumerable<ClayNamedCondition> Choices(ClayFilterGroupNode group)
            => group.Nodes.OfType<ClayNamedCondition>().Concat(group.Nodes.OfType<ClayFilterGroupNode>().SelectMany(Choices));
        var selected=root==null ? [] : Choices(root).ToArray();
        if (selected.Any(x=>x.Kind!="Склады") || selected.Length>0 && catalog==null)
            throw new FormatException("Недоступное условие склада.");
        var allowed=selected.Length==0 ? null : await catalog!.ResolveGridAsync(actor,selected.Select(x=>x.Id).ToArray(),token);
        var where=ClayCompositeSqlBuilder.Build(root,args,Columns,null,x=>allowed![x.Id]);
        return (source,args,where);
    }

}
