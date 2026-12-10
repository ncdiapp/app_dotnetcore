using APP.Components.EntityDto;
using Newtonsoft.Json;

namespace APP.BL.Tests.AIAgent;

public class ActionAttributeQueryMapDeserializeTests
{
    [Fact]
    public void QueryParamMappingList_deserializes_KeyValuePair_minus_one()
    {
        const string json =
            "{\"QueryParamMappingList\":[{\"Key\":\"referenceid\",\"Value\":-1}],\"RestApiDbImportSettingId\":8}";
        var a = JsonConvert.DeserializeObject<AppActionAttributeDto>(json);
        Assert.NotNull(a);
        Assert.NotNull(a.QueryParamMappingList);
        Assert.Single(a.QueryParamMappingList);
        Assert.Equal("referenceid", a.QueryParamMappingList[0].Key);
        Assert.Equal(-1, a.QueryParamMappingList[0].Value);
    }
}
