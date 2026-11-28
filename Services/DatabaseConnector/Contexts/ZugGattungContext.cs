using EBuEf2IVU.Services.DatabaseConnector.Models;
using Microsoft.EntityFrameworkCore;

namespace EBuEf2IVU.Services.DatabaseConnector.Contexts
{
    internal class ZugGattungContext(string connectionString)
        : BaseContext(connectionString)
    {
        #region Public Properties

        public DbSet<ZugGattung> Zuggattungen { get; set; }

        #endregion Public Properties
    }
}