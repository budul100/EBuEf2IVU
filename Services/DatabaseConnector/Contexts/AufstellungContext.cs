using EBuEf2IVU.Services.DatabaseConnector.Models;
using Microsoft.EntityFrameworkCore;

namespace EBuEf2IVU.Services.DatabaseConnector.Contexts
{
    internal class AufstellungContext(string connectionString)
        : BaseContext(connectionString)
    {
        #region Public Properties

        public DbSet<Aufstellung> Aufstellungen { get; set; }

        #endregion Public Properties
    }
}