using System.Data;

using Extrode.Jaunty.Internals.Entity;
using Extrode.Jaunty.Internals.Write;

namespace Extrode.Jaunty;

public static partial class Jaunty
{
    private static void PrepareInsertParameters(IDbCommand command, EntityMetadata metadata)
    {
        IReadOnlyList<ColumnMetadata> columns = metadata.InsertColumns;

        for (int i = 0; i < columns.Count; i++)
        {
            ColumnMetadata col = columns[i];

            IDbDataParameter param = command.CreateParameter();
            param.ParameterName = "@" + PlaceholderName.For(col.ColumnName);
            command.Parameters.Add(param);
        }
    }

    private static void PrepareUpdateParameters(IDbCommand command, EntityMetadata metadata)
    {
        IReadOnlyList<ColumnMetadata> updateColumns = metadata.UpdateColumns;
        IReadOnlyList<ColumnMetadata> primaryKeys = metadata.PrimaryKeys;

        for (int i = 0; i < updateColumns.Count; i++)
        {
            ColumnMetadata col = updateColumns[i];

            IDbDataParameter param = command.CreateParameter();
            param.ParameterName = "@" + PlaceholderName.For(col.ColumnName);
            command.Parameters.Add(param);
        }

        for (int i = 0; i < primaryKeys.Count; i++)
        {
            ColumnMetadata key = primaryKeys[i];
            IDbDataParameter param = command.CreateParameter();
            param.ParameterName = "@" + PlaceholderName.For(key.ColumnName);
            command.Parameters.Add(param);
        }
    }

    private static void PrepareDeleteParameters(IDbCommand command, EntityMetadata metadata)
    {
        IReadOnlyList<ColumnMetadata> deleteColumns = metadata.DeleteColumns;

        for (int i = 0; i < deleteColumns.Count; i++)
        {
            ColumnMetadata key = deleteColumns[i];
            IDbDataParameter param = command.CreateParameter();
            param.ParameterName = "@" + PlaceholderName.For(key.ColumnName);
            command.Parameters.Add(param);
        }
    }
}