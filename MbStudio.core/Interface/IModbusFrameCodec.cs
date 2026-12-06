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
        byte[] BuildReadHoldingRegisters(byte slace, byte functionCode, ushort startAddress, ushort quantity);
        //写入单个数据
        byte[] BuildWriteSingleRequest(byte slave, byte functionCode, ushort startAddress, ushort value);
        //写入多个数据
        byte[] BuildWriteMultipleRequest(byte slave, ushort startAddress, ushort[] value);
        //写入多个线圈状态
        byte[] BuildWriteMultipleCoilsRequest(byte slave, ushort startAddress, bool[] values);
        //验证
        ModbusFrame Parse(byte[] frame,byte slaveId,byte functionCode);
    }
}
