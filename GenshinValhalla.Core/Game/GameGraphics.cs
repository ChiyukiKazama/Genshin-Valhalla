using System.Text.Json;
using Microsoft.Win32;

namespace GenshinValhalla.Services;

// Only the two nested graphics strings belong to a preset. Never persist GENERAL_DATA itself.
public sealed record GameGraphics(bool Overseas,string GraphicsData,string PerformanceData)
{
    private const string GeneralData="GENERAL_DATA_h2389025596";

    private static RegistryKey SettingsKey(bool overseas,bool writable)
    {
        var path=overseas ? @"Software\miHoYo\Genshin Impact" : @"Software\miHoYo\原神";
        return Registry.CurrentUser.OpenSubKey(path,writable) ??
            throw new IOException("请先在游戏内设置画质并退出游戏。");
    }

    private static byte[] Read(RegistryKey key) => key.GetValue(GeneralData) as byte[]
        ?? throw new IOException("未找到游戏画质设置，请在游戏内保存一次。");

    internal static GameGraphics Capture(bool overseas)
    {
        using var key=SettingsKey(overseas,false);
        return Capture(Read(key),overseas);
    }

    internal static GameGraphics Capture(byte[] source,bool overseas)
    {
        using var doc=JsonDocument.Parse(source.AsMemory(0,source.AsSpan().TrimEnd((byte)0).Length));
        string Field(string name) => doc.RootElement.TryGetProperty(name,out var value) && value.ValueKind==JsonValueKind.String
            ? value.GetString()! : throw new InvalidDataException("缺少游戏画质设置，请在游戏内保存一次。");
        var graphics=new GameGraphics(overseas,Field("graphicsData"),Field("globalPerfData"));
        graphics.Validate();
        return graphics;
    }

    private void Validate()
    {
        static void Check(string text,string field)
        {
            using var data=JsonDocument.Parse(text);
            if (data.RootElement.ValueKind!=JsonValueKind.Object || !data.RootElement.TryGetProperty(field,out var value)
                || value.ValueKind!=JsonValueKind.Array)
                throw new InvalidDataException("游戏画质数据格式不受支持。");
        }
        Check(GraphicsData,"customVolatileGrades");
        Check(PerformanceData,"saveItems");
    }

    // Splice only the two string tokens. Keep all other settings, whitespace and the original terminator intact.
    internal byte[] Merge(byte[] source,bool overseas)
    {
        if (overseas!=Overseas) throw new InvalidOperationException("画质预设与当前客户端区服不一致。");
        Validate();
        Capture(source,overseas);
        var reader=new Utf8JsonReader(source.AsSpan().TrimEnd((byte)0));
        using var result=new MemoryStream();
        int offset=0;
        bool graphics=false,performance=false;
        while (reader.Read())
        {
            if (reader.TokenType!=JsonTokenType.PropertyName || reader.CurrentDepth!=1) continue;
            bool isGraphics=reader.ValueTextEquals("graphicsData"u8);
            if (!isGraphics && !reader.ValueTextEquals("globalPerfData"u8)) continue;
            if ((isGraphics ? graphics : performance) || !reader.Read() || reader.TokenType!=JsonTokenType.String)
                throw new InvalidDataException("游戏画质字段重复或格式无效。");
            if (isGraphics) graphics=true;
            else performance=true;
            result.Write(source,offset,(int)reader.TokenStartIndex-offset);
            result.Write(JsonSerializer.SerializeToUtf8Bytes(isGraphics ? GraphicsData : PerformanceData));
            offset=(int)reader.BytesConsumed;
        }
        if (!graphics || !performance) throw new InvalidDataException("缺少游戏画质字段。");
        result.Write(source,offset,source.Length-offset);
        return result.ToArray();
    }

    internal void Restore(bool overseas)
    {
        using var key=SettingsKey(overseas,true);
        byte[] current=Read(key);
        byte[] next=Merge(current,overseas);
        if (!Read(key).AsSpan().SequenceEqual(current))
            throw new IOException("游戏设置已被其他程序修改，请重试。");
        key.SetValue(GeneralData,next,RegistryValueKind.Binary);
    }
}
