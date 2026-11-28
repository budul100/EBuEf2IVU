using System.Collections.Generic;
using EBuEf2IVU.Shareds.Commons.Models;

namespace EBuEf2IVU.Shareds.Commons.Interfaces
{
    public interface IMessage2TrainRunConverter
    {
        #region Public Methods

        IEnumerable<TrainRun> Convert(IEnumerable<TrainPathMessage> messages);

        #endregion Public Methods
    }
}