using MbStudio.core.Service;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MbStudio.core.Interface
{
    public interface IModbusFrameCodec
    {
        //组帧,读取
        byte[] BuildReadHoldingRegisters(byte slaveId, byte functionCode, ushort startAddress, ushort quantity);
        //写入单个数据
        byte[] BuildWriteSingleRequest(byte slaveId, ushort startAddress, ushort value);
        //写入多个数据
        byte[] BuildWriteMultipleRequest(byte slaveId, ushort startAddress, ushort[] value);
        //写入多个线圈状态
        byte[] BuildWriteMultipleCoilsRequest(byte slaveId, ushort startAddress, bool[] values);
        //写入单个线圈
        byte[] BuildWriteSingleCoilsRequest(byte slaveId, ushort startAddress, bool isOn);
        //验证
        ModbusFrame Parse(byte[] frame,byte slaveId,byte functionCode);
    }
}
