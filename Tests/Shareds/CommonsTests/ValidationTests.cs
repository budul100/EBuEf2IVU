using System.IO;
using EBuEf2IVU.Shareds.Commons.Extensions;
using EBuEf2IVU.Shareds.Commons.Models;
using Newtonsoft.Json;

namespace EBuEf2IVU.CommonsTests;

public class ValidationTests
{
    #region Public Methods

    [Fact]
    public void GetInvalidFields_EmptyRealTimeMessage_ReturnsRequiredFields()
    {
        var result = new RealTimeMessage().GetInvalidFields();

        Assert.Equal(["betriebsstelle", "simulationszeit"], result);
    }

    [Fact]
    public void GetInvalidFields_EmptyTrainPathMessage_ReturnsRequiredFields()
    {
        var result = new TrainPathMessage().GetInvalidFields();

        Assert.Equal(["betriebsstelle", "zug_id", "zugnummer"], result);
    }

    [Fact]
    public void GetInvalidFields_SampleMessages_ReturnsNothing()
    {
        var path = Path.GetFullPath("../../../../../Services/TrainPathSender/Messages.json");
        var messages = JsonConvert.DeserializeObject<TrainPathMessage[]>(File.ReadAllText(path));

        Assert.NotNull(messages);
        Assert.All(messages, m => Assert.Empty(m.GetInvalidFields()));
    }

    #endregion Public Methods
}
