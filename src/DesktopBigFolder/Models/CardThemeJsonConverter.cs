// 文件：src\DesktopBigFolder\Models\CardThemeJsonConverter.cs
// 说明：卡片主题的 JSON 读写（v1.9.0）。
//       v1.8 及更早把主题存成 "White" / "Black"，v1.9.0 起改名 "Light" / "Dark"，
//       这里负责把旧名字读成新值，同时把新值按新名字写回去。

using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesktopBigFolder.Models;

/// <summary>
/// <see cref="CardTheme"/> 的序列化适配器。
///
/// 为什么需要它：配置里枚举是以**字符串**存的（<c>JsonStringEnumConverter</c>），
/// 所以把 <c>White/Black</c> 改名成 <c>Light/Dark</c> 之后，旧配置文件里的
/// "Black" 会反序列化失败 —— 而配置读取失败会整份回退默认值，用户的 10 个条目
/// 和所有外观设置会一起丢失。这个转换器让旧名字继续可用，代价只有几十行。
///
/// 读取规则：
///  - 字符串：Light/White → Light，Dark/Black → Dark，System、Wallpaper 原样；
///  - 数字：0–3 直接映射（旧配置若被手改成数字也能读）；
///  - 其它（null、对象、越界数字）：回落 Light，**绝不抛异常**。
/// 写入规则：一律写新名字，旧版本不再回头读新文件（版本只向前兼容）。
/// </summary>
public sealed class CardThemeJsonConverter : JsonConverter<CardTheme>
{
    public override CardTheme Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
                var raw = reader.GetString();
                return raw?.Trim().ToLowerInvariant() switch
                {
                    "light" or "white" => CardTheme.Light,
                    "dark" or "black" => CardTheme.Dark,
                    "system" => CardTheme.System,
                    "wallpaper" => CardTheme.Wallpaper,
                    _ => CardTheme.Light
                };

            case JsonTokenType.Number:
                if (reader.TryGetInt32(out var value))
                {
                    return value switch
                    {
                        1 => CardTheme.Dark,
                        2 => CardTheme.System,
                        3 => CardTheme.Wallpaper,
                        _ => CardTheme.Light
                    };
                }
                break;
        }

        reader.Skip();
        return CardTheme.Light;
    }

    public override void Write(Utf8JsonWriter writer, CardTheme value, JsonSerializerOptions options)
        => writer.WriteStringValue(value switch
        {
            CardTheme.Dark => "Dark",
            CardTheme.System => "System",
            CardTheme.Wallpaper => "Wallpaper",
            _ => "Light"
        });
}
