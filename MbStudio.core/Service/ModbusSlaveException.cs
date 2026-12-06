namespace MbStudio.core.Service
{
    /// <summary>
    /// 从站返回异常应答（功能码最高位为 1）时抛出。
    /// 注意：这不是“通讯失败”，从站是活着并且明确拒绝了这次请求，
    /// 所以上层应该提示“改点位配置”，而不是报警说设备掉线。
    /// </summary>
    public sealed class ModbusSlaveException : Exception
    {
        public ModbusSlaveException(byte slaveId, byte functionCode, byte exceptionCode)
            : base($"从站 {slaveId} 拒绝请求（功能码 0x{functionCode:X2}）：异常码 0x{exceptionCode:X2} {Explain(exceptionCode)}")
        {
            SlaveId = slaveId;
            FunctionCode = functionCode;
            ExceptionCode = exceptionCode;
        }

        public byte SlaveId { get; }
        public byte FunctionCode { get; }
        public byte ExceptionCode { get; }

        /// <summary>异常码的中文含义（Modbus 规范定义，面试常问）</summary>
        public static string Explain(byte code) => code switch
        {
            0x01 => "非法功能：从站不支持这个功能码",
            0x02 => "非法数据地址：起始地址 + 数量超出从站数据区",
            0x03 => "非法数据值：数量或写入值超出允许范围",
            0x04 => "从站设备故障：执行过程中出现不可恢复错误",
            0x05 => "确认：从站已接受请求，正在处理（需稍后查询）",
            0x06 => "从站忙：正在执行长任务，请稍后重发",
            0x08 => "存储奇偶校验错：从站存储器校验失败",
            0x0A => "网关路径不可用",
            0x0B => "网关目标设备无响应",
            _ => "未定义的异常码"
        };
    }
}
