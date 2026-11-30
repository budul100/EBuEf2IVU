using System;
using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microting.EntityFrameworkCore.MySql.Infrastructure;

namespace EBuEf2IVU.Services.DatabaseConnector.Contexts
{
    internal abstract class BaseContext(string connectionString)
        : DbContext
    {
        #region Private Fields

        // AutoDetect opens a connection, so the detected version is cached per connection string.
        private static readonly ConcurrentDictionary<string, ServerVersion> serverVersions = new();

        #endregion Private Fields

        #region Protected Methods

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            optionsBuilder.UseMySql(
                connectionString: connectionString,
                serverVersion: serverVersions.GetOrAdd(connectionString, key => ServerVersion.AutoDetect(key)),
                mySqlOptionsAction: o => o.DefaultDataTypeMappings(NoneBooleanTypeMapping()));
        }

        #endregion Protected Methods

        #region Private Methods

        private static Func<MySqlDefaultDataTypeMappings, MySqlDefaultDataTypeMappings> NoneBooleanTypeMapping()
        {
            return m => m.WithClrBoolean(MySqlBooleanType.None);
        }

        #endregion Private Methods
    }
}
