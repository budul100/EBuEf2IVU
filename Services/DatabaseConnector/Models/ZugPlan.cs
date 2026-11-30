using System.ComponentModel.DataAnnotations.Schema;

namespace EBuEf2IVU.Services.DatabaseConnector.Models;

[Table("fahrplan_zuege")]
internal sealed class ZugPlan
    : Zug
{
    #region Public Properties

    [Column("fahrplanversion_id")]
    public int FahrplanId { get; set; }

    #endregion Public Properties
}
