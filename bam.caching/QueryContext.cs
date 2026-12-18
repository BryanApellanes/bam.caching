using System.Collections;
using Bam.Data;
using Bam.Data.Repositories;

namespace Bam.Caching
{
    /// <summary>
    /// Encapsulates a data source and query filter pair, used as a cache key for query results.
    /// </summary>
    public class QueryContext
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="QueryContext"/> class.
        /// </summary>
        /// <param name="datasource">The queryable data source.</param>
        /// <param name="filter">The query filter to apply.</param>
        public QueryContext(IQueryFilterable datasource, QueryFilter filter)
        {
            DataSource = datasource;
            Filter = filter;
        }

        QueryFilter _filter = null!;
        string _filterText = string.Empty;
        List<ParameterValue> _parameterValues = new List<ParameterValue>();

        /// <summary>
        /// Gets or sets the query filter. Setting it takes a snapshot of the filter's text and of every parameter's
        /// type and value; equality and the hash code use that snapshot, so two filters that render the same SQL
        /// but bind different values are different keys (bam.caching#9). Changing the filter's tokens after the
        /// context is built does not change the key: build a new context instead.
        /// </summary>
        public QueryFilter Filter
        {
            get => _filter;
            set
            {
                _filter = value;
                // The text stays in the key: it carries the columns, operators and token structure, which the values
                // alone don't (Name = @p vs Name <> @p bind the same value).
                _filterText = value?.Parse() ?? string.Empty;
                _parameterValues = Snapshot(value);
            }
        }

        /// <summary>
        /// Gets or sets the queryable data source.
        /// </summary>
        public IQueryFilterable DataSource { get; set; }

        /// <summary>
        /// Executes the query filter against the data source and returns typed results.
        /// </summary>
        /// <typeparam name="T">The type of results to retrieve.</typeparam>
        /// <returns>The query results.</returns>
        public IEnumerable<T> Retrieve<T>() where T : class, new()
        {
            return DataSource.Query<T>(this.Filter);
        }

        public IEnumerable<object> Retrieve(Type type)
        {
            return DataSource.Query(type, Filter);
        }

        public override bool Equals(object? obj)
        {
            if (obj is QueryContext ctx)
            {
                return string.Equals(ctx._filterText, _filterText, StringComparison.Ordinal)
                    && ctx._parameterValues.SequenceEqual(_parameterValues)
                    && Equals(ctx.DataSource, DataSource);
            }
            return false;
        }

        public override int GetHashCode()
        {
            HashCode hash = new HashCode();
            hash.Add(_filterText, StringComparer.Ordinal);
            foreach (ParameterValue parameterValue in _parameterValues)
            {
                hash.Add(parameterValue);
            }
            hash.Add(DataSource);
            return hash.ToHashCode();
        }

        private static List<ParameterValue> Snapshot(QueryFilter? filter)
        {
            List<ParameterValue> values = new List<ParameterValue>();
            if (filter is null)
            {
                return values;
            }
            foreach (IParameterInfo parameter in filter.Parameters)
            {
                // Key on what gets bound: ParameterBuilder binds an IN list from InComparison.Values (a copy taken at
                // construction, publicly settable), not from Value, which still holds the caller's original array.
                object? bound = parameter is InComparison inComparison ? inComparison.Values : parameter.Value;
                Add(values, bound);
            }
            return values;
        }

        private static void Add(List<ParameterValue> values, object? value)
        {
            if (value is IEnumerable enumerable && value is not string)
            {
                // Collections (IN lists, byte arrays) compare by their elements, not by reference; the count marker
                // keeps (a, b), (c) apart from (a), (b, c). Bam.Data.Vector is not IEnumerable: it compares through its
                // own Equals/GetHashCode.
                List<object?> items = enumerable.Cast<object?>().ToList();
                values.Add(new ParameterValue(value.GetType(), items.Count));
                foreach (object? item in items)
                {
                    Add(values, item);
                }
                return;
            }
            if (value is DateTime dateTime)
            {
                // DateTime.Equals ignores Kind, but providers bind Utc and Local differently (e.g. timestamptz).
                values.Add(new ParameterValue(typeof(DateTime), (dateTime.Ticks, dateTime.Kind)));
                return;
            }
            values.Add(new ParameterValue(value?.GetType(), value));
        }

        /// <summary>
        /// One bound value in a cache key: its runtime type and the value itself, so 1 and 1L, or "1" and 1, differ.
        /// </summary>
        private readonly record struct ParameterValue(Type? Type, object? Value);
    }
}
