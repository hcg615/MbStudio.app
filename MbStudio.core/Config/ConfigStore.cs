using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using MbStudio.core.Service;

// WPF 项目的隐式 using 里没有 System.IO：因为 Path 会和 System.Windows.Shapes.Path 撞名。
// 这里显式引进来，再给 IO 版的 Path 起个别名，避免一写 Path 就歧义。
using IOPath = System.IO.Path;

namespace MbStudio.core.Config
{
    /// <summary>
    /// config.json 的读写。三条规则：
    ///   ① 读不到不算错 —— 首次运行、文件被删、格式被改坏，都降级用默认值，绝不让程序起不来。
    ///   ② 只在"文件不存在"时才自动写一份 —— 读成功时不动文件，否则会把手改的内容覆盖掉。
    ///   ③ 写是原子的 —— 先写 .tmp 再 Move 覆盖，避免断电/崩溃留下半截 json。
    /// </summary>
    public static class ConfigStore
    {
        private static readonly JsonSerializerOptions Options = new()
        {
            WriteIndented = true,               // 人能读、能手改，这是配置文件的意义
            PropertyNameCaseInsensitive = true, // 容忍手写成 "Port" / "port"

            // 输出 camelCase（"baudRate"），符合 JSON 惯例；
            // 读取时上面那句 CaseInsensitive 保证 "BaudRate" 也认
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,

            // 不加这个，中文会被写成 "\u6E29\u5EA6"，配置文件直接没法看
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        /// <summary>和 exe 同级。调试时在 bin/Debug/net9.0-windows/ 下</summary>
        public static string FilePath => IOPath.Combine(AppContext.BaseDirectory, "config.json");

        public static AppConfig Load()
        {
            try
            {
                if (!File.Exists(FilePath))
                {
                    // 首次运行：给一份默认的，并写出去，用户可以直接打开编辑
                    AppConfig fresh = CreateDefault();
                    Save(fresh);
                    return fresh;
                }

                string json = File.ReadAllText(FilePath);
                AppConfig? config = JsonSerializer.Deserialize<AppConfig>(json, Options);

                // 内容能解析但等于空的，也算没配好
                if (config is null || config.Tags is null || config.Tags.Count == 0)
                {
                    LogManage.Log("配置文件内容为空，使用默认配置", LogManage.LogLevel.warning);
                    return CreateDefault();
                }

                // JSON 里显式写 "serial": null 时反序列化会给 null，这里补上，别让调用方踩空
                config.Serial ??= new SerialConfig();
                config.Tags ??= new List<TagConfig>();

                return config;
            }
            catch (JsonException ex)
            {
                // 手改配置少个逗号、多一行注释都会走到这里。
                // 这里是"降级"而不是"吞掉"：记日志 + 用默认值继续跑。
                LogManage.Log($"配置文件格式错误，使用默认配置：{ex.Message}", LogManage.LogLevel.warning);
                return CreateDefault();
            }
            catch (IOException ex)
            {
                LogManage.Log($"配置文件读取失败，使用默认配置：{ex.Message}", LogManage.LogLevel.warning);
                return CreateDefault();
            }
        }

        public static void Save(AppConfig config)
        {
            string json = JsonSerializer.Serialize(config, Options);
            string tmp = FilePath + ".tmp";

            File.WriteAllText(tmp, json);
            File.Move(tmp, FilePath, overwrite: true);   // 同分区上是原子替换
        }

        /// <summary>首次运行、或配置读坏时用的那套</summary>
        public static AppConfig CreateDefault() => new()
        {
            Serial = new SerialConfig { Port = "", BaudRate = 9600, DataBits = 8, Parity = "None", StopBits = "One" },
            SlaveId = 1,
            Tags = new List<TagConfig>
            {
                new() { Address = 0, Name = "温度", Unit = "℃",   Scale = 0.1, Decimals = 1 },
                new() { Address = 1, Name = "湿度", Unit = "%RH", Scale = 0.1, Decimals = 1 },
                new() { Address = 2, Name = "气压", Unit = "hPa", Scale = 1,   Decimals = 0 },
                new() { Address = 3, Name = "露点", Unit = "℃",   Scale = 0.1, Decimals = 1, Signed = true },
            }
        };
    }
}
