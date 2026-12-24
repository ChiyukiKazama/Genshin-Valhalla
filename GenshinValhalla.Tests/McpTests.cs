using System.Text;
using System.Text.Json;
using GenshinValhalla.Services.Mcp;
using Xunit;

namespace GenshinValhalla.Tests;
public class McpTests
{
    private static McpHttpRequest Create(string method,string? tool=null, string? origin=null)
    {
        var headers=new Dictionary<string,string>{{"Host","127.0.0.1:8790"}};
        if (origin!=null) headers.Add("Origin",origin);
        return new() { Method="POST",Path="/mcp", Headers=headers,
            Body=JsonSerializer.SerializeToUtf8Bytes(new {jsonrpc="2.0",id=1,method,@params=new {name=tool,arguments=new {}}}) };
    }

    [Fact]
    public async Task PublishedToolsExcludeRemovedFeatures()
    {
        using var service=new LocalMcp((_,_,_)=>throw new InvalidOperationException());
        var reply=await service.Handle(Create("tools/list"),default);
        Assert.Contains("get_plugin_config",reply.Body);
        Assert.Contains("get_gacha_overview",reply.Body);
        Assert.DoesNotContain("install_plugin",reply.Body);
        Assert.DoesNotContain("achievement",reply.Body);
    }

    [Fact]
    public async Task RejectWebOriginsAndUnknownMethodsBeforeDispatch()
    {
        int invoked=0;
        using var service=new LocalMcp((_,_,_)=>{invoked++;return Task.FromResult<object>(true);});
        Assert.Equal(403,(await service.Handle(Create("tools/call","start_game","https://example.invalid"),default)).StatusCode);
        Assert.Contains("-32601",(await service.Handle(Create("tools/call","install_plugin"),default)).Body);
        Assert.Equal(0,invoked);
        await service.Handle(Create("tools/call","set_plugin_config"),default);
        Assert.Equal(1,invoked);
    }
}
