namespace HCAnim

open System
open System.Text

module Formats =

    let private readCString (bytes: ReadOnlySpan<byte>) =
        let len = bytes.IndexOf 0uy
        let slice = if len >= 0 then bytes.Slice(0, len) else bytes
        Encoding.UTF8.GetString slice

    type PapAnimation =
        {
            Name: string
            Type: uint16
            ContainerIndex: int
        }

    type PapFile =
        {
            Version: uint32
            ModelId: uint16
            BaseType: byte
            Variant: byte
            Animations: PapAnimation[]
            Payload: byte[]
            Footer: byte[]
        }

    [<Literal>]
    let private PapMagic = 0x20706170u

    let parsePap (data: byte[]) : PapFile =
        if data.Length < 26 then invalidArg (nameof data) "File too small to be a .pap."
        let magic = BitConverter.ToUInt32(data, 0)
        if magic <> PapMagic then
            invalidArg (nameof data) $"Bad .pap magic 0x%08X{magic} (expected 0x%08X{PapMagic})."

        let version      = BitConverter.ToUInt32(data, 4)
        let numAnims     = int (BitConverter.ToUInt16(data, 8))
        let modelId      = BitConverter.ToUInt16(data, 10)
        let baseType     = data[12]
        let variant      = data[13]
        let infoOffset   = int (BitConverter.ToUInt32(data, 14))
        let payloadOffset  = int (BitConverter.ToUInt32(data, 18))
        let footerOffset = int (BitConverter.ToUInt32(data, 22))

        if payloadOffset > data.Length || footerOffset > data.Length || payloadOffset > footerOffset then
            invalidArg (nameof data) ".pap offsets out of range."

        let animations =
            Array.init numAnims (fun i ->
                let off = infoOffset + i * 40
                {
                    Name = readCString (ReadOnlySpan(data, off, 32))
                    Type = BitConverter.ToUInt16(data, off + 32)
                    ContainerIndex = int (BitConverter.ToUInt16(data, off + 34))
                }
            )

        {
            Version = version
            ModelId = modelId
            BaseType = baseType
            Variant = variant
            Animations = animations
            Payload = data[payloadOffset .. footerOffset - 1]
            Footer = data[footerOffset ..]
        }

    type SklbFile =
        {
            Version: uint32
            Payload: byte[]
        }

    [<Literal>]
    let private SklbMagic = 0x736B6C62u

    let parseSklb (data: byte[]) : SklbFile =
        if data.Length < 12 then invalidArg (nameof data) "File too small to be a .sklb."
        let magic = BitConverter.ToUInt32(data, 0)
        if magic <> SklbMagic then
            invalidArg (nameof data) $"Bad .sklb magic 0x%08X{magic} (expected 0x%08X{SklbMagic})."

        let version = BitConverter.ToUInt32(data, 4)
        let payloadOffset =
            if (version >>> 16) = 0x3132u then
                int (BitConverter.ToUInt16(data, 10))
            else
                int (BitConverter.ToUInt32(data, 12))

        if payloadOffset <= 0 || payloadOffset >= data.Length then
            invalidArg (nameof data) $".sklb payload offset {payloadOffset} out of range."

        {
            Version = version
            Payload = data[payloadOffset ..]
        }