using MbStudio.core.Interface;
using MbStudio.core.Service;



ModbusRtuCodec codec = new ModbusRtuCodec();

Console.WriteLine(Convert.ToHexString(codec.BuildReadHoldingRegisters(1, 0x03, 0, 2)));
Console.WriteLine(Convert.ToHexString(codec.BuildWriteSingleRequest(1, 0x06, 0x0005, 0x001E)));
Console.WriteLine(Convert.ToHexString(codec.BuildWriteMultipleRequest(1, 0x0000, new ushort[] { 1, 2 })));
Console.WriteLine(Convert.ToHexString(codec.BuildWriteMultipleCoilsRequest(
    1, 0x0000, new bool[] { true, false, false, false, false, false, false, true, true })));
Console.Read();
