using APP.Components.EntityDto;
using App.BL;

namespace APP.BL.Tests.TenantBusiness;

public class MasterDetailCompositeKeyTests
{
    [Fact]
    public void GetOneUnitCombineKey_UsesAllPrimaryKeyFields()
    {
        var unit = new AppTransactionUnitExDto
        {
            PrimaryKeyDbfieldList = new List<string> { "OrderId", "LineNumber" }
        };

        var first = AppMasterDetailFormDataSaveBL.GetOneUnitCombineKey(
            unit,
            new Dictionary<string, object>
            {
                ["OrderId"] = 10,
                ["LineNumber"] = 1
            });

        var second = AppMasterDetailFormDataSaveBL.GetOneUnitCombineKey(
            unit,
            new Dictionary<string, object>
            {
                ["OrderId"] = 10,
                ["LineNumber"] = 2
            });

        Assert.NotEqual(first, second);
        Assert.Contains("OrderId=2:10", first);
        Assert.Contains("LineNumber=1:1", first);
    }

    [Fact]
    public void GetOneUnitCombineKey_PreservesMissingKeyState()
    {
        var unit = new AppTransactionUnitExDto
        {
            PrimaryKeyDbfieldList = new List<string> { "OrderId", "LineNumber" }
        };

        var key = AppMasterDetailFormDataSaveBL.GetOneUnitCombineKey(
            unit,
            new Dictionary<string, object>
            {
                ["OrderId"] = 10
            });

        Assert.Contains("LineNumber=6:<NULL>", key);
    }
}
