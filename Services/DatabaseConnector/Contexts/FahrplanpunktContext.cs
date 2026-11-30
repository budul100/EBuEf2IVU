using EBuEf2IVU.Services.DatabaseConnector.Models;
using Microsoft.EntityFrameworkCore;

namespace EBuEf2IVU.Services.DatabaseConnector.Contexts;

internal sealed class FahrplanpunktContext(string connectionString)
    : BaseContext(connectionString)
{
    #region Public Properties

    public DbSet<FahrplanPunkt> Fahrplanpunkte { get; set; }

    #endregion Public Properties
}
