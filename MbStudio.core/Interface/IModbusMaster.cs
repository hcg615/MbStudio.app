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
    }
}
