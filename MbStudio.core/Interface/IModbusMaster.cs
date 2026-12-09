using MbStudio.core.Service;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MbStudio.core.Interface
{
    /// <summary>
    /// 主站业务语义层：只暴露“读什么 / 写什么”，
    /// 一问一答、超时、重试、帧校验全在实现里，调用方看不见。
    /// </summary>
    public interface IModbusMaster
    {
        // ---- 读 ----
        ushort[] ReadHoldingRegisters(byte slaveId, ushort startAddress, ushort quantity);   // 03
        ushort[] ReadInputRegisters(byte slaveId, ushort startAddress, ushort quantity);     // 04
        bool[] ReadCoils(byte slaveId, ushort startAddress, ushort quantity);                // 01
        bool[] ReadDiscreteInputs(byte slaveId, ushort startAddress, ushort quantity);       // 02

        // ---- 写 ----
        void WriteSingleRegister(byte slaveId, ushort address, ushort value);                // 06
        void WriteMultipleRegisters(byte slaveId, ushort startAddress, ushort[] values);     // 10
        void WriteSingleCoil(byte slaveId, ushort address, bool on);                         // 05
        void WriteMultipleCoils(byte slaveId, ushort startAddress, bool[] values);           // 0F

        // ---- 诊断：状态栏、报文框、成功率都读这几个 ----
        // 放进接口的理由：调用方拿到的永远是 IModbusMaster，如果诊断属性留在实现类上，
        // 上层就得为了读一次耗时强转成 ModbusRtuMaster —— 那接口就白抽了。
        int SuccessCount { get; }
        int FailCount { get; }
        double LastElapsedMs { get; }
        string LastRequestHex { get; }
        string LastResponseHex { get; }
        string LastError { get; }
    }
}
