using System;
using System.ComponentModel.DataAnnotations.Schema;

namespace EBuEf2IVU.Services.DatabaseConnector.Models
{
    [Table("fahrplan_session")]
    internal class Sitzung
    {
        #region Public Properties

        [Column("fahrplan_id")]
        public int FahrplanId { get; set; }

        [Column("id")]
        public int Id { get; set; }

        [Column("sim_ivutag")]
        public DateTime? IvuDatum { get; set; }

        [Column("name")]
        public string? Name { get; set; }

        [Column("real_startzeit")]
        public int RealStartzeit { get; set; }

        [Column("sessionkey")]
        public string? SessionKey { get; set; }

        [Column("sim_startzeit")]
        public int SimStartzeit { get; set; }

        [Column("sim_wochentag")]
        public string? SimWochentag { get; set; }

        [Column("status")]
        public byte Status { get; set; }

        [Column("timeshift")]
        public int Verschiebung { get; set; }

        #endregion Public Properties
    }
}
