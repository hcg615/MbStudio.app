using MbStudio.core.Service;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MbStudio.core.Interface
{
    internal class excise
    {
        public byte[] BuildReadHoldingRegisters(byte slaveId,byte functionCode,ushort startAdress,ushort quantity)
        {
            //请求帧固定为8
            byte[] frame = new byte[8];
            frame[0] = slaveId;
            frame[1] = functionCode;
            frame[2] = (byte)(startAdress >> 8);
            frame[3] = (byte)(startAdress & 0xff);
            frame[4] = (byte)(quantity >> 8);
            frame[5] = (byte)(quantity & 0xff);
            Span<byte> frameSpan = frame.AsSpan(0, frame.Length - 2);
            ushort crc = GetCrc.Compute(frameSpan);
            frame[6] = (byte)(crc & 0xff);
            frame[7] = (byte)(crc >> 8);
            return frame;
        }

        public byte[] BuildWriteMultipleCoilsRequest(byte slaveId,ushort startAdress, bool[] values)
        {
            int countbyte = (9 + values.Length) / 8;
            byte[] frame = new byte[9+countbyte];
            frame[0] = slaveId;
            frame[1] = 0x0f;
            frame[2] = (byte)(startAdress >> 8);
            frame[3] = (byte)(startAdress & 0xff);
            frame[4] = (byte)(values.Length >> 8);
            frame[5] = (byte)(values.Length & 0xff);
            frame[6] = (byte)countbyte;
            for(int i = 0; i < values.Length; i++)
            {
                if (values[i])
                    frame[7 + i / 8] = (byte)(1 << (i % 8));
            }
            Span<byte> frameSpan = frame.AsSpan(0, frame.Length - 2);
            ushort crc = GetCrc.Compute(frameSpan);
            frame[frame.Length - 2] = (byte)(crc & 0xff);
            frame[frame.Length -1 ] = (byte)(crc >> 8);
            return frame;
        }

        public byte[] BuildWriteMultipleRequest(byte slaveId,ushort startAdress,ushort[] values)
        {
            byte[] frame = new byte[9+values.Length * 2];
            frame[0] = slaveId;
            frame[1] = 0x10;
            frame[2] = (byte)(startAdress >> 8);
            frame[3] = (byte)(startAdress & 0xff);
            frame[4] = (byte)(values.Length >> 8);
            frame[5] = (byte)(values.Length & 0xff);
            frame[6] = (byte)(values.Length * 2);
            for(int i = 0; i < values.Length; i++)
            {
                frame[7 + i * 2] = (byte)(values[i] >> 8);
                frame[8 + i * 2] = (byte)(values[i] & 0xff);
            }
            Span<byte> frameSpan = frame.AsSpan(0, frame.Length - 2);
            ushort crc = GetCrc.Compute(frameSpan);
            frame[frame.Length - 2] = (byte)(crc & 0xff);
            frame[frame.Length -1 ] = (byte)(crc >> 8);
            return frame;
        }

        public byte[] BuildWriteSingleCoilsRequest(byte slaveId,ushort startAdress,bool isOn)
        {
            byte[] frame = new byte[8];
            frame[0] = slaveId;
            frame[1] = 0x05;
            frame[2] = (byte)(startAdress >> 8);
            frame[3] = (byte)(startAdress & 0xff);
            frame[4] = isOn ? (byte)0xff : (byte)0x00;
            frame[5] = 0x00;
            Span<byte> frameSpan = frame.AsSpan(0, frame.Length - 2);
            ushort crc = GetCrc.Compute(frameSpan);
            frame[6] = (byte)(crc & 0xff);
            frame[7] = (byte)(crc >> 8);
            return frame;
        }

        public byte[] BuildWriteSingleRequest(byte slaveId,ushort startAdress,ushort value)
        {
            byte[] frame = new byte[8];
            frame[0] = slaveId;
            frame[1] = 0x06;
            frame[2] = (byte)(startAdress >> 8);
            frame[3] = (byte)(startAdress & 0xff);
            frame[4] = (byte)(value >> 8);
            frame[5] = (byte)(value & 0xff);
            Span<byte> frameSpan = frame.AsSpan(0, frame.Length - 2);
            ushort crc = GetCrc.Compute(frameSpan);
            frame[6] = (byte)(crc & 0xff);
            frame[7] = (byte)(crc >> 8);
            return frame;
        }

        public ModbusFrame Parse(byte[] frame,byte slaveId,byte functionCode)
        {
            if (frame.Length < 5)
                throw new InvalidDataException("Modbus RTU 帧长度不足");
            if (frame[0] != slaveId)
                throw new InvalidDataException("从站编号不正确");
            if ((frame[1]& 0x7f) != functionCode)
                throw new InvalidDataException("功能码不正确");
            if ((frame[1] & 0x80) != 0)
            {
                if (frame.Length != 5) throw new InvalidDataException("异常码长度不正确");
                new ModbusFrame(true, frame[2], Array.Empty<ushort>());
            }
            if ((5 + frame[2]) != frame.Length) throw new InvalidDataException("数据长度不正确");
            byte func = (byte)(frame[1] & 0x7f);
            if(func == 1 || func == 2)
            {
                int count = frame[2];
                bool[] colis = new bool[count * 8];
                for(int i =0; i<colis.Length; i++)
                {
                    colis[i] = ((frame[3 + i / 8]) & (1 << (i % 8))) != 0;
                }
                return new ModbusFrame(false, 0, Array.Empty<ushort>(), colis);
            }
            int count2 = frame[2]/2;
            ushort[] reg = new ushort[count2];
            for(int i = 0; i < reg.Length; i++)
            {
                reg[i] = (ushort)(frame[3+i*2] << 8 | frame[3+i*2+1]);
            }
            return new ModbusFrame(false, 0, reg);
        }

        

    }

}
