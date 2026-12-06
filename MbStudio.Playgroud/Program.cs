using MbStudio.core.Interface;
using MbStudio.core.Service;



ModbusRtuCodec codec = new ModbusRtuCodec();

Console.WriteLine(Convert.ToHexString(codec.BuildReadHoldingRegisters(1, 0x03, 0, 2)));
Console.WriteLine(Convert.ToHexString(codec.BuildWriteSingleRequest(1, 0x06, 0x0005, 0x001E)));
Console.WriteLine(Convert.ToHexString(codec.BuildWriteMultipleRequest(1, 0x0000, new ushort[] { 1, 2 })));
Console.WriteLine(Convert.ToHexString(codec.BuildWriteMultipleCoilsRequest(
    1, 0x0000, new bool[] { true, false, false, false, false, false, false, true, true })));
// ===== Parse 功能码分流验收：01 读线圈（位打包反解）=====
// 帧：01 01 02 95 01 17 6C —— 从站1，读线圈，2 个数据字节，0x95 / 0x01
// 期望：1,0,1,0,1,0,0,1,1,0,0,0,0,0,0,0   （前 9 个是你请求的，后面 7 个是补齐位）
var coilFrame = codec.Parse(Convert.FromHexString("0101029501176C"), 1, 0x01);
Console.WriteLine("01 分流 -> " + string.Join(",", coilFrame.Coils.Select(b => b ? 1 : 0)));

// ================= 验收脚本：模拟从站 + 主站 =================
// 这一段的期望输出（你写完 ModbusRtuMaster 之后，必须一模一样）：
//   读 4 个寄存器：231, 568, 1013, 25        ← 模拟从站的初值，温度会漂移所以数字可能略有出入
//   写单个：TX 01060005001E19C3 -> RX 01060005001E19C3
//   写多个：TX 01100006000306000100020003DA9E -> RX 0110000600036009
//   越界读取 -> ModbusSlaveException：从站 1 拒绝请求（功能码 0x03）：异常码 0x02 非法数据地址
//
// 四个方法现在都是 throw new NotImplementedException()，所以从这里开始会断。
// 顺序建议：Fill → ExpectedResponseLength → ReadResponse → ExecuteRead → 读方法 → ExecuteWrite → 写方法。
Console.WriteLine("\n--- 模拟从站 + 主站 ---");

var slave = new SimulatedSlave(1);
slave.Open();
var master = new ModbusRtuMaster(slave, codec, retries: 0);

ushort[] regs = master.ReadHoldingRegisters(1, 0, 4);
Console.WriteLine($"读 4 个寄存器：{string.Join(", ", regs)}");
Console.WriteLine($"  TX {master.LastRequestHex}");
Console.WriteLine($"  RX {master.LastResponseHex}   {master.LastElapsedMs:0.00} ms");

master.WriteSingleRegister(1, 5, 0x001E);
Console.WriteLine($"写单个：TX {master.LastRequestHex} -> RX {master.LastResponseHex}");

master.WriteMultipleRegisters(1, 6, new ushort[] { 1, 2, 3 });
Console.WriteLine($"写多个：TX {master.LastRequestHex} -> RX {master.LastResponseHex}");

try
{
    master.ReadHoldingRegisters(1, 60, 10);   // 60+10 超出 64 个寄存器
}
catch (Exception ex)
{
    Console.WriteLine($"越界读取 -> {ex.GetType().Name}：{ex.Message}");
}

Console.Read();
