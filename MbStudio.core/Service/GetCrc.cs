using System;

namespace MbStudio.core.Service
{
    /// <summary>
    /// Modbus RTU 的 CRC16：初值 0xFFFF，多项式 0xA001（0x8005 的位反转），结果低字节在前。
    /// </summary>
    public static class GetCrc
    {
        public static ushort Compute(ReadOnlySpan<byte> datas)
        {
            ushort crc = 0xFFFF;

            foreach (byte b in datas)
            {
                crc ^= b;                           // 先和当前字节异或
                for (int bit = 0; bit < 8; bit++)   // 一个字节 8 位
                {
                    // 最低位为 1：右移后与多项式异或；为 0：只右移
                    if ((crc & 1u) == 1) crc = (ushort)(crc >> 1 ^ 0xA001);
                    else crc = (ushort)(crc >> 1);
                }
            }

            return crc;   // 发送时低字节在前，即 (byte)(crc & 0xFF), (byte)(crc >> 8)
        }
    }
}
