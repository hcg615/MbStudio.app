using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MbStudio.core.Service
{
    public static class LogManage
    {
        public enum LogLevel
        {
            Info,
            error,
            warning
        }
        // 没人订阅时就是 null，调用点用 ?.Invoke 判空，所以这里必须标可空
        public static event Action<string, LogLevel>? LogMessage;
        public static void Log(string message, LogLevel level = LogLevel.Info)
        {
            LogMessage?.Invoke(message,level);
        }
    }
}
