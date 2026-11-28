using EBuEf2IVU.Services.DatabaseConnector.Models;
using Microsoft.EntityFrameworkCore;

namespace EBuEf2IVU.Services.DatabaseConnector.Contexts
{
    internal class SitzungContext(string connectionString)
        : BaseContext(connectionString)
    {
        #region Public Properties

        public DbSet<Sitzung> Sitzungen { get; set; }

        #endregion Public Properties
    }
}