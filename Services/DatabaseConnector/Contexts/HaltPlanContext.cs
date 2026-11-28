using EBuEf2IVU.Services.DatabaseConnector.Models;
using Microsoft.EntityFrameworkCore;

namespace EBuEf2IVU.Services.DatabaseConnector.Contexts
{
    internal class HaltPlanContext(string connectionString)
        : BaseContext(connectionString)
    {
        #region Public Properties

        public DbSet<HaltPlan> Halte { get; set; }

        #endregion Public Properties
    }
}