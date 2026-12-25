using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace ProGPU.DirectX;

internal static class ProGpuDirectXBytecodeTranslator
{
    // Standard Direct3D 10/11 SM4/SM5 opcodes (d3d11TokenizedProgramFormat.hpp)
    private const uint OpcodeAdd = 0x00;
    private const uint OpcodeAnd = 0x01;
    private const uint OpcodeBreak = 0x02;
    private const uint OpcodeBreakC = 0x03;
    private const uint OpcodeContinue = 0x07;
    private const uint OpcodeContinueC = 0x08;
    private const uint OpcodeDiscard = 0x0D;
    private const uint OpcodeDiv = 0x0E;
    private const uint OpcodeDp2 = 0x0F;
    private const uint OpcodeDp3 = 0x10;
    private const uint OpcodeDp4 = 0x11;
    private const uint OpcodeElse = 0x12;
    private const uint OpcodeEndIf = 0x15;
    private const uint OpcodeEndLoop = 0x16;
    private const uint OpcodeEq = 0x18;
    private const uint OpcodeExp = 0x19;
    private const uint OpcodeFrc = 0x1A;
    private const uint OpcodeFtoI = 0x1B;
    private const uint OpcodeFtoU = 0x1C;
    private const uint OpcodeGe = 0x1D;
    private const uint OpcodeIAdd = 0x1E;
    private const uint OpcodeIf = 0x1F;
    private const uint OpcodeIEq = 0x20;
    private const uint OpcodeIGe = 0x21;
    private const uint OpcodeILt = 0x22;
    private const uint OpcodeIMad = 0x23;
    private const uint OpcodeIMax = 0x24;
    private const uint OpcodeIMin = 0x25;
    private const uint OpcodeIMul = 0x26;
    private const uint OpcodeINe = 0x27;
    private const uint OpcodeINeg = 0x28;
    private const uint OpcodeIShl = 0x29;
    private const uint OpcodeIShr = 0x2A;
    private const uint OpcodeItoF = 0x2B;
    private const uint OpcodeLog = 0x2F;
    private const uint OpcodeLoop = 0x30;
    private const uint OpcodeLt = 0x31;
    private const uint OpcodeMad = 0x32;
    private const uint OpcodeMin = 0x33;
    private const uint OpcodeMax = 0x34;
    private const uint OpcodeMov = 0x36;
    private const uint OpcodeMovC = 0x37;
    private const uint OpcodeMul = 0x38;
    private const uint OpcodeNe = 0x39;
    private const uint OpcodeNop = 0x3A;
    private const uint OpcodeOr = 0x3C;
    private const uint OpcodeRet = 0x3E;
    private const uint OpcodeRsq = 0x44;
    private const uint OpcodeSample = 0x45;
    private const uint OpcodeSampleL = 0x48;
    private const uint OpcodeSqrt = 0x4B;
    private const uint OpcodeUtoF = 0x56;
    private const uint OpcodeXor = 0x57;
    private const uint OpcodeDclResource = 0x58;
    private const uint OpcodeDclConstantBuffer = 0x59;
    private const uint OpcodeDclSampler = 0x5A;
    private const uint OpcodeDclInput = 0x5F;
    private const uint OpcodeDclInputSgv = 0x60;
    private const uint OpcodeDclInputSiv = 0x61;
    private const uint OpcodeDclInputPs = 0x62;
    private const uint OpcodeDclInputPsSgv = 0x63;
    private const uint OpcodeDclInputPsSiv = 0x64;
    private const uint OpcodeDclOutput = 0x65;
    private const uint OpcodeDclOutputSgv = 0x66;
    private const uint OpcodeDclOutputSiv = 0x67;
    private const uint OpcodeDclTemps = 0x68;
    private const uint OpcodeDclGlobalFlags = 0x6A;
    private const uint OpcodeSync = 0x77;
    private const uint OpcodeDclThreadGroup = 0x9B;
    private const uint OpcodeDclUavRaw = 0x9D;
    private const uint OpcodeDclUavStructured = 0x9E;
    private const uint OpcodeDclResourceRaw = 0xA1;
    private const uint OpcodeDclResourceStructured = 0xA2;
    private const uint OpcodeLdRaw = 0xA5;
    private const uint OpcodeStoreRaw = 0xA6;
    private const uint OpcodeLdStructured = 0xA7;
    private const uint OpcodeStoreStructured = 0xA8;

    // Operand types
    private const uint OperandTemp = 0;
    private const uint OperandInput = 1;
    private const uint OperandOutput = 2;
    private const uint OperandImmediate32 = 4;
    private const uint OperandSampler = 6;
    private const uint OperandResource = 7;
    private const uint OperandConstantBuffer = 8;
    private const uint OperandNull = 13;
    private const uint OperandThreadId = 20;
    private const uint OperandThreadGroupId = 21;
    private const uint OperandThreadIdInGroup = 22;
    private const uint OperandThreadIdInGroupFlattened = 23;
    private const uint OperandUnorderedAccessView = 30;

    private readonly record struct DecodedOperand(
        uint Type,
        uint NumComponents,
        uint SelectionMode,
        uint WriteMask,
        uint Swizzle,
        uint SelectComponent,
        uint IndexDim,
        uint Index0,
        uint Index1,
        uint[] Immediates,
        bool Negate,
        bool Abs);

    private sealed class BytecodeModuleState
    {
        public uint TempCount { get; set; }
        public Dictionary<uint, uint> ConstantBufferSizes { get; } = new();
        public Dictionary<uint, uint> TextureResourceDims { get; } = new();
        public Dictionary<uint, uint> StructuredSrvStrides { get; } = new();
        public HashSet<uint> RawSrvSlots { get; } = new();
        public Dictionary<uint, uint> StructuredUavStrides { get; } = new();
        public HashSet<uint> RawUavSlots { get; } = new();
        public HashSet<uint> SamplerSlots { get; } = new();
        public HashSet<uint> InputRegisters { get; } = new();
        public HashSet<uint> OutputRegisters { get; } = new();
        public (uint X, uint Y, uint Z) ThreadGroupSize { get; set; } = (1, 1, 1);
        public bool UsesThreadId { get; set; }
        public bool UsesThreadGroupId { get; set; }
        public bool UsesThreadIdInGroup { get; set; }
        public bool UsesThreadIdInGroupFlattened { get; set; }
    }

    public static bool TryTranslate(
        DxShaderDescriptor descriptor,
        ProGpuDirectXShaderBytecodeInfo? bytecodeInfo,
        out string wgsl)
    {
        wgsl = string.Empty;
        if (descriptor.SourceKind != DxShaderSourceKind.HlslBytecode ||
            descriptor.Bytecode.IsEmpty ||
            bytecodeInfo is null ||
            !bytecodeInfo.IsValid ||
            bytecodeInfo.ContainerKind != DxShaderBytecodeContainerKind.Dxbc)
        {
            return false;
        }

        var programChunk = bytecodeInfo.GetChunk("SHEX") ?? bytecodeInfo.GetChunk("SHDR");
        if (programChunk is null || programChunk.Size <= 8u)
        {
            return false;
        }

        var bytecode = descriptor.Bytecode.Span;
        var dataOffset = checked((int)programChunk.Offset + 8);
        var dataLength = checked((int)programChunk.Size);
        if (dataOffset < 0 || dataLength <= 8 || dataOffset + dataLength > bytecode.Length || (dataLength % 4) != 0)
        {
            return false;
        }

        var chunkSpan = bytecode.Slice(dataOffset, dataLength);
        var dwordCount = dataLength / 4;
        var declaredLength = BinaryPrimitives.ReadUInt32LittleEndian(chunkSpan[4..8]);
        if (declaredLength <= 2u || declaredLength > (uint)dwordCount)
        {
            return false;
        }

        var dwords = new uint[declaredLength];
        for (var i = 0; i < dwords.Length; i++)
        {
            dwords[i] = BinaryPrimitives.ReadUInt32LittleEndian(chunkSpan.Slice(i * 4, 4));
        }

        var stage = descriptor.Stage;
        var expectedStage = bytecodeInfo.ProgramKind switch
        {
            DxShaderProgramKind.Vertex => DxShaderStage.Vertex,
            DxShaderProgramKind.Pixel => DxShaderStage.Pixel,
            DxShaderProgramKind.Compute => DxShaderStage.Compute,
            _ => stage
        };
        if (expectedStage != stage)
        {
            return false;
        }

        var state = new BytecodeModuleState();
        var bodyStatements = new List<string>();
        var indentLevel = 1;
        var executableInstructionCount = 0;

        var cursor = 2;
        while (cursor < dwords.Length)
        {
            var opToken = dwords[cursor];
            var opcode = opToken & 0x7FFu;
            var instLen = (int)((opToken >> 24) & 0x7Fu);
            if (instLen <= 0 || cursor + instLen > dwords.Length)
            {
                return false;
            }

            var saturate = ((opToken >> 13) & 1u) != 0;
            var testNonZero = ((opToken >> 18) & 1u) != 0;
            var nextCursor = cursor + instLen;
            var opPos = cursor + 1;

            var extended = (opToken & 0x80000000u) != 0;
            while (extended && opPos < nextCursor)
            {
                extended = (dwords[opPos] & 0x80000000u) != 0;
                opPos++;
            }

            switch (opcode)
            {
                case OpcodeNop:
                case OpcodeDclGlobalFlags:
                    break;

                case OpcodeDclTemps:
                    if (opPos < nextCursor)
                    {
                        state.TempCount = Math.Max(state.TempCount, dwords[opPos]);
                    }

                    break;

                case OpcodeDclThreadGroup:
                    if (opPos + 2 < nextCursor)
                    {
                        state.ThreadGroupSize = (
                            Math.Max(1u, dwords[opPos]),
                            Math.Max(1u, dwords[opPos + 1]),
                            Math.Max(1u, dwords[opPos + 2]));
                    }

                    break;

                case OpcodeDclConstantBuffer:
                    if (TryDecodeOperand(dwords, ref opPos, nextCursor, out var cbOp))
                    {
                        state.ConstantBufferSizes[cbOp.Index0] = Math.Max(1u, cbOp.Index1);
                    }

                    break;

                case OpcodeDclResource:
                    if (TryDecodeOperand(dwords, ref opPos, nextCursor, out var resOp))
                    {
                        var dim = (opToken >> 11) & 0x1Fu;
                        state.TextureResourceDims[resOp.Index0] = dim;
                    }

                    break;

                case OpcodeDclResourceRaw:
                    if (TryDecodeOperand(dwords, ref opPos, nextCursor, out var rawSrvOp))
                    {
                        state.RawSrvSlots.Add(rawSrvOp.Index0);
                    }

                    break;

                case OpcodeDclResourceStructured:
                    if (TryDecodeOperand(dwords, ref opPos, nextCursor, out var structSrvOp))
                    {
                        var stride = opPos < nextCursor ? dwords[opPos] : 4u;
                        state.StructuredSrvStrides[structSrvOp.Index0] = Math.Max(4u, stride);
                    }

                    break;

                case OpcodeDclUavRaw:
                    if (TryDecodeOperand(dwords, ref opPos, nextCursor, out var rawUavOp))
                    {
                        state.RawUavSlots.Add(rawUavOp.Index0);
                    }

                    break;

                case OpcodeDclUavStructured:
                    if (TryDecodeOperand(dwords, ref opPos, nextCursor, out var structUavOp))
                    {
                        var stride = opPos < nextCursor ? dwords[opPos] : 4u;
                        state.StructuredUavStrides[structUavOp.Index0] = Math.Max(4u, stride);
                    }

                    break;

                case OpcodeDclSampler:
                    if (TryDecodeOperand(dwords, ref opPos, nextCursor, out var sampOp))
                    {
                        state.SamplerSlots.Add(sampOp.Index0);
                    }

                    break;

                case OpcodeDclInput:
                case OpcodeDclInputSgv:
                case OpcodeDclInputSiv:
                case OpcodeDclInputPs:
                case OpcodeDclInputPsSgv:
                case OpcodeDclInputPsSiv:
                    if (TryDecodeOperand(dwords, ref opPos, nextCursor, out var inOp))
                    {
                        TrackSystemInputOperand(inOp, state);
                        if (inOp.Type == OperandInput)
                        {
                            state.InputRegisters.Add(inOp.Index0);
                        }
                    }

                    break;

                case OpcodeDclOutput:
                case OpcodeDclOutputSgv:
                case OpcodeDclOutputSiv:
                    if (TryDecodeOperand(dwords, ref opPos, nextCursor, out var outOp) && outOp.Type == OperandOutput)
                    {
                        state.OutputRegisters.Add(outOp.Index0);
                    }

                    break;

                case OpcodeRet:
                    executableInstructionCount++;
                    if (nextCursor < dwords.Length)
                    {
                        bodyStatements.Add(Indent(indentLevel) + EmitReturnStatement(stage, bytecodeInfo, state));
                    }

                    break;

                case OpcodeIf:
                    executableInstructionCount++;
                    if (!TryDecodeOperand(dwords, ref opPos, nextCursor, out var ifCond))
                    {
                        return false;
                    }

                    TrackOperandUsage(ifCond, state);
                    var condScalar = FormatScalarUintExpr(ifCond);
                    bodyStatements.Add($"{Indent(indentLevel)}if ({condScalar} {(testNonZero ? "!= 0u" : "== 0u")}) {{");
                    indentLevel++;
                    break;

                case OpcodeElse:
                    executableInstructionCount++;
                    indentLevel = Math.Max(1, indentLevel - 1);
                    bodyStatements.Add($"{Indent(indentLevel)}}} else {{");
                    indentLevel++;
                    break;

                case OpcodeEndIf:
                    executableInstructionCount++;
                    indentLevel = Math.Max(1, indentLevel - 1);
                    bodyStatements.Add($"{Indent(indentLevel)}}}");
                    break;

                case OpcodeLoop:
                    executableInstructionCount++;
                    bodyStatements.Add($"{Indent(indentLevel)}loop {{");
                    indentLevel++;
                    break;

                case OpcodeEndLoop:
                    executableInstructionCount++;
                    indentLevel = Math.Max(1, indentLevel - 1);
                    bodyStatements.Add($"{Indent(indentLevel)}}}");
                    break;

                case OpcodeBreak:
                    executableInstructionCount++;
                    bodyStatements.Add($"{Indent(indentLevel)}break;");
                    break;

                case OpcodeBreakC:
                    executableInstructionCount++;
                    if (!TryDecodeOperand(dwords, ref opPos, nextCursor, out var breakCond))
                    {
                        return false;
                    }

                    TrackOperandUsage(breakCond, state);
                    bodyStatements.Add($"{Indent(indentLevel)}if ({FormatScalarUintExpr(breakCond)} {(testNonZero ? "!= 0u" : "== 0u")}) {{ break; }}");
                    break;

                case OpcodeContinue:
                    executableInstructionCount++;
                    bodyStatements.Add($"{Indent(indentLevel)}continue;");
                    break;

                case OpcodeContinueC:
                    executableInstructionCount++;
                    if (!TryDecodeOperand(dwords, ref opPos, nextCursor, out var contCond))
                    {
                        return false;
                    }

                    TrackOperandUsage(contCond, state);
                    bodyStatements.Add($"{Indent(indentLevel)}if ({FormatScalarUintExpr(contCond)} {(testNonZero ? "!= 0u" : "== 0u")}) {{ continue; }}");
                    break;

                case OpcodeDiscard:
                    executableInstructionCount++;
                    if (stage != DxShaderStage.Pixel || !TryDecodeOperand(dwords, ref opPos, nextCursor, out var discCond))
                    {
                        return false;
                    }

                    TrackOperandUsage(discCond, state);
                    bodyStatements.Add($"{Indent(indentLevel)}if ({FormatScalarUintExpr(discCond)} {(testNonZero ? "!= 0u" : "== 0u")}) {{ discard; }}");
                    break;

                case OpcodeSync:
                    executableInstructionCount++;
                    var syncFlags = (opToken >> 11) & 0xFu;
                    if ((syncFlags & 0xAu) != 0)
                    {
                        bodyStatements.Add($"{Indent(indentLevel)}storageBarrier();");
                    }

                    if ((syncFlags & 0x5u) != 0)
                    {
                        bodyStatements.Add($"{Indent(indentLevel)}workgroupBarrier();");
                    }

                    break;

                case OpcodeStoreRaw:
                case OpcodeStoreStructured:
                    executableInstructionCount++;
                    if (!TryTranslateBufferStore(opcode, dwords, ref opPos, nextCursor, state, Indent(indentLevel), bodyStatements))
                    {
                        return false;
                    }

                    break;

                case OpcodeLdRaw:
                case OpcodeLdStructured:
                    executableInstructionCount++;
                    if (!TryTranslateBufferLoad(opcode, dwords, ref opPos, nextCursor, state, Indent(indentLevel), bodyStatements))
                    {
                        return false;
                    }

                    break;

                default:
                    executableInstructionCount++;
                    if (!TryTranslateAluOrSample(opcode, saturate, dwords, ref opPos, nextCursor, state, Indent(indentLevel), bodyStatements))
                    {
                        return false;
                    }

                    break;
            }

            cursor = nextCursor;
        }

        if (executableInstructionCount == 0)
        {
            return false;
        }

        wgsl = EmitWgslModule(descriptor, bytecodeInfo, state, bodyStatements);
        return !string.IsNullOrWhiteSpace(wgsl);
    }

    private static bool TryTranslateAluOrSample(
        uint opcode,
        bool saturate,
        uint[] dwords,
        ref int opPos,
        int endPos,
        BytecodeModuleState state,
        string indent,
        List<string> statements)
    {
        if (!TryDecodeOperand(dwords, ref opPos, endPos, out var dst))
        {
            return false;
        }

        TrackOperandUsage(dst, state);
        if (opcode == OpcodeIMul)
        {
            if (!TryDecodeOperand(dwords, ref opPos, endPos, out var dstLo) ||
                !TryDecodeOperand(dwords, ref opPos, endPos, out var imulA) ||
                !TryDecodeOperand(dwords, ref opPos, endPos, out var imulB))
            {
                return false;
            }

            TrackOperandUsage(dstLo, state);
            TrackOperandUsage(imulA, state);
            TrackOperandUsage(imulB, state);
            var prodExpr = $"bitcast<vec4<f32>>(bitcast<vec4<i32>>({FormatFloat4Expr(imulA)}) * bitcast<vec4<i32>>({FormatFloat4Expr(imulB)}))";
            if (dstLo.Type != OperandNull)
            {
                EmitMaskedAssign(dstLo, prodExpr, saturate: false, indent, statements);
            }

            return true;
        }

        string rhsExpr;
        switch (opcode)
        {
            case OpcodeMov:
            {
                if (!TryDecodeOperand(dwords, ref opPos, endPos, out var s0))
                {
                    return false;
                }

                TrackOperandUsage(s0, state);
                rhsExpr = FormatFloat4Expr(s0);
                break;
            }
            case OpcodeAdd:
            case OpcodeMul:
            case OpcodeDiv:
            case OpcodeMin:
            case OpcodeMax:
            {
                if (!TryDecodeOperand(dwords, ref opPos, endPos, out var s0) ||
                    !TryDecodeOperand(dwords, ref opPos, endPos, out var s1))
                {
                    return false;
                }

                TrackOperandUsage(s0, state);
                TrackOperandUsage(s1, state);
                var a = FormatFloat4Expr(s0);
                var b = FormatFloat4Expr(s1);
                rhsExpr = opcode switch
                {
                    OpcodeAdd => $"({a} + {b})",
                    OpcodeMul => $"({a} * {b})",
                    OpcodeDiv => $"({a} / {b})",
                    OpcodeMin => $"min({a}, {b})",
                    OpcodeMax => $"max({a}, {b})",
                    _ => a
                };
                break;
            }
            case OpcodeMad:
            {
                if (!TryDecodeOperand(dwords, ref opPos, endPos, out var s0) ||
                    !TryDecodeOperand(dwords, ref opPos, endPos, out var s1) ||
                    !TryDecodeOperand(dwords, ref opPos, endPos, out var s2))
                {
                    return false;
                }

                TrackOperandUsage(s0, state);
                TrackOperandUsage(s1, state);
                TrackOperandUsage(s2, state);
                rhsExpr = $"({FormatFloat4Expr(s0)} * {FormatFloat4Expr(s1)} + {FormatFloat4Expr(s2)})";
                break;
            }
            case OpcodeMovC:
            {
                if (!TryDecodeOperand(dwords, ref opPos, endPos, out var cond) ||
                    !TryDecodeOperand(dwords, ref opPos, endPos, out var tVal) ||
                    !TryDecodeOperand(dwords, ref opPos, endPos, out var fVal))
                {
                    return false;
                }

                TrackOperandUsage(cond, state);
                TrackOperandUsage(tVal, state);
                TrackOperandUsage(fVal, state);
                rhsExpr = $"select({FormatFloat4Expr(fVal)}, {FormatFloat4Expr(tVal)}, bitcast<vec4<u32>>({FormatFloat4Expr(cond)}) != vec4<u32>(0u))";
                break;
            }
            case OpcodeDp2:
            case OpcodeDp3:
            case OpcodeDp4:
            {
                if (!TryDecodeOperand(dwords, ref opPos, endPos, out var s0) ||
                    !TryDecodeOperand(dwords, ref opPos, endPos, out var s1))
                {
                    return false;
                }

                TrackOperandUsage(s0, state);
                TrackOperandUsage(s1, state);
                var suffix = opcode switch
                {
                    OpcodeDp2 => ".xy",
                    OpcodeDp3 => ".xyz",
                    _ => string.Empty
                };
                rhsExpr = $"vec4<f32>(dot(({FormatFloat4Expr(s0)}){suffix}, ({FormatFloat4Expr(s1)}){suffix}))";
                break;
            }
            case OpcodeSqrt:
            case OpcodeRsq:
            case OpcodeFrc:
            case OpcodeExp:
            case OpcodeLog:
            {
                if (!TryDecodeOperand(dwords, ref opPos, endPos, out var s0))
                {
                    return false;
                }

                TrackOperandUsage(s0, state);
                var a = FormatFloat4Expr(s0);
                rhsExpr = opcode switch
                {
                    OpcodeSqrt => $"sqrt({a})",
                    OpcodeRsq => $"inverseSqrt({a})",
                    OpcodeFrc => $"fract({a})",
                    OpcodeExp => $"exp2({a})",
                    OpcodeLog => $"log2({a})",
                    _ => a
                };
                break;
            }
            case OpcodeEq:
            case OpcodeNe:
            case OpcodeLt:
            case OpcodeGe:
            {
                if (!TryDecodeOperand(dwords, ref opPos, endPos, out var s0) ||
                    !TryDecodeOperand(dwords, ref opPos, endPos, out var s1))
                {
                    return false;
                }

                TrackOperandUsage(s0, state);
                TrackOperandUsage(s1, state);
                var op = opcode switch
                {
                    OpcodeEq => "==",
                    OpcodeNe => "!=",
                    OpcodeLt => "<",
                    _ => ">="
                };
                rhsExpr = $"bitcast<vec4<f32>>(select(vec4<u32>(0u), vec4<u32>(0xFFFFFFFFu), ({FormatFloat4Expr(s0)}) {op} ({FormatFloat4Expr(s1)})))";
                break;
            }
            case OpcodeIAdd:
            case OpcodeIMin:
            case OpcodeIMax:
            case OpcodeAnd:
            case OpcodeOr:
            case OpcodeXor:
            case OpcodeIShl:
            case OpcodeIShr:
            case OpcodeIEq:
            case OpcodeINe:
            case OpcodeILt:
            case OpcodeIGe:
            {
                if (!TryDecodeOperand(dwords, ref opPos, endPos, out var s0) ||
                    !TryDecodeOperand(dwords, ref opPos, endPos, out var s1))
                {
                    return false;
                }

                TrackOperandUsage(s0, state);
                TrackOperandUsage(s1, state);
                var aU = $"bitcast<vec4<u32>>({FormatFloat4Expr(s0)})";
                var bU = $"bitcast<vec4<u32>>({FormatFloat4Expr(s1)})";
                var aI = $"bitcast<vec4<i32>>({FormatFloat4Expr(s0)})";
                var bI = $"bitcast<vec4<i32>>({FormatFloat4Expr(s1)})";
                rhsExpr = opcode switch
                {
                    OpcodeIAdd => $"bitcast<vec4<f32>>({aI} + {bI})",
                    OpcodeIMin => $"bitcast<vec4<f32>>(min({aI}, {bI}))",
                    OpcodeIMax => $"bitcast<vec4<f32>>(max({aI}, {bI}))",
                    OpcodeAnd => $"bitcast<vec4<f32>>({aU} & {bU})",
                    OpcodeOr => $"bitcast<vec4<f32>>({aU} | {bU})",
                    OpcodeXor => $"bitcast<vec4<f32>>({aU} ^ {bU})",
                    OpcodeIShl => $"bitcast<vec4<f32>>({aU} << ({bU} & vec4<u32>(31u)))",
                    OpcodeIShr => $"bitcast<vec4<f32>>({aI} >> ({bU} & vec4<u32>(31u)))",
                    OpcodeIEq => $"bitcast<vec4<f32>>(select(vec4<u32>(0u), vec4<u32>(0xFFFFFFFFu), {aI} == {bI}))",
                    OpcodeINe => $"bitcast<vec4<f32>>(select(vec4<u32>(0u), vec4<u32>(0xFFFFFFFFu), {aI} != {bI}))",
                    OpcodeILt => $"bitcast<vec4<f32>>(select(vec4<u32>(0u), vec4<u32>(0xFFFFFFFFu), {aI} < {bI}))",
                    OpcodeIGe => $"bitcast<vec4<f32>>(select(vec4<u32>(0u), vec4<u32>(0xFFFFFFFFu), {aI} >= {bI}))",
                    _ => FormatFloat4Expr(s0)
                };
                break;
            }
            case OpcodeIMad:
            {
                if (!TryDecodeOperand(dwords, ref opPos, endPos, out var s0) ||
                    !TryDecodeOperand(dwords, ref opPos, endPos, out var s1) ||
                    !TryDecodeOperand(dwords, ref opPos, endPos, out var s2))
                {
                    return false;
                }

                TrackOperandUsage(s0, state);
                TrackOperandUsage(s1, state);
                TrackOperandUsage(s2, state);
                rhsExpr = $"bitcast<vec4<f32>>(bitcast<vec4<i32>>({FormatFloat4Expr(s0)}) * bitcast<vec4<i32>>({FormatFloat4Expr(s1)}) + bitcast<vec4<i32>>({FormatFloat4Expr(s2)}))";
                break;
            }
            case OpcodeINeg:
            case OpcodeFtoI:
            case OpcodeFtoU:
            case OpcodeItoF:
            case OpcodeUtoF:
            {
                if (!TryDecodeOperand(dwords, ref opPos, endPos, out var s0))
                {
                    return false;
                }

                TrackOperandUsage(s0, state);
                var a = FormatFloat4Expr(s0);
                rhsExpr = opcode switch
                {
                    OpcodeINeg => $"bitcast<vec4<f32>>(-bitcast<vec4<i32>>({a}))",
                    OpcodeFtoI => $"bitcast<vec4<f32>>(vec4<i32>({a}))",
                    OpcodeFtoU => $"bitcast<vec4<f32>>(vec4<u32>({a}))",
                    OpcodeItoF => $"vec4<f32>(bitcast<vec4<i32>>({a}))",
                    OpcodeUtoF => $"vec4<f32>(bitcast<vec4<u32>>({a}))",
                    _ => a
                };
                break;
            }
            case OpcodeSample:
            {
                if (!TryDecodeOperand(dwords, ref opPos, endPos, out var coordOp) ||
                    !TryDecodeOperand(dwords, ref opPos, endPos, out var resOp) ||
                    !TryDecodeOperand(dwords, ref opPos, endPos, out var sampOp))
                {
                    return false;
                }

                TrackOperandUsage(coordOp, state);
                var coord = FormatFloat4Expr(coordOp);
                rhsExpr = $"textureSample(t{resOp.Index0}, s{sampOp.Index0}, ({coord}).xy)";
                break;
            }
            case OpcodeSampleL:
            {
                if (!TryDecodeOperand(dwords, ref opPos, endPos, out var coordOp) ||
                    !TryDecodeOperand(dwords, ref opPos, endPos, out var resOp) ||
                    !TryDecodeOperand(dwords, ref opPos, endPos, out var sampOp) ||
                    !TryDecodeOperand(dwords, ref opPos, endPos, out var lodOp))
                {
                    return false;
                }

                TrackOperandUsage(coordOp, state);
                TrackOperandUsage(lodOp, state);
                var coord = FormatFloat4Expr(coordOp);
                var lod = $"({FormatFloat4Expr(lodOp)}).x";
                rhsExpr = $"textureSampleLevel(t{resOp.Index0}, s{sampOp.Index0}, ({coord}).xy, {lod})";
                break;
            }
            default:
                return false;
        }

        EmitMaskedAssign(dst, rhsExpr, saturate, indent, statements);
        return true;
    }

    private static bool TryTranslateBufferLoad(
        uint opcode,
        uint[] dwords,
        ref int opPos,
        int endPos,
        BytecodeModuleState state,
        string indent,
        List<string> statements)
    {
        if (!TryDecodeOperand(dwords, ref opPos, endPos, out var dst) ||
            !TryDecodeOperand(dwords, ref opPos, endPos, out var addr0))
        {
            return false;
        }

        TrackOperandUsage(dst, state);
        TrackOperandUsage(addr0, state);

        DecodedOperand srcBuf;
        string wordIndexExpr;
        if (opcode == OpcodeLdStructured)
        {
            if (!TryDecodeOperand(dwords, ref opPos, endPos, out var byteOffsetOp) ||
                !TryDecodeOperand(dwords, ref opPos, endPos, out srcBuf))
            {
                return false;
            }

            TrackOperandUsage(byteOffsetOp, state);
            var stride = srcBuf.Type == OperandUnorderedAccessView
                ? (state.StructuredUavStrides.TryGetValue(srcBuf.Index0, out var us) ? us : 4u)
                : (state.StructuredSrvStrides.TryGetValue(srcBuf.Index0, out var ss) ? ss : 4u);
            wordIndexExpr = $"(({FormatScalarUintExpr(addr0)} * {stride}u + {FormatScalarUintExpr(byteOffsetOp)}) / 4u)";
        }
        else
        {
            if (!TryDecodeOperand(dwords, ref opPos, endPos, out srcBuf))
            {
                return false;
            }

            wordIndexExpr = $"({FormatScalarUintExpr(addr0)} / 4u)";
        }

        var bufName = srcBuf.Type == OperandUnorderedAccessView ? $"u{srcBuf.Index0}" : $"t{srcBuf.Index0}";
        var mask = dst.WriteMask == 0 ? 0xFu : dst.WriteMask;
        var dstName = FormatDestinationName(dst);
        var lane = 0u;
        for (var c = 0; c < 4; c++)
        {
            if ((mask & (1u << c)) == 0)
            {
                continue;
            }

            var comp = "xyzw"[c];
            var idx = lane == 0 ? wordIndexExpr : $"({wordIndexExpr} + {lane}u)";
            statements.Add($"{indent}{dstName}.{comp} = bitcast<f32>({bufName}[{idx}]);");
            lane++;
        }

        return true;
    }

    private static bool TryTranslateBufferStore(
        uint opcode,
        uint[] dwords,
        ref int opPos,
        int endPos,
        BytecodeModuleState state,
        string indent,
        List<string> statements)
    {
        if (!TryDecodeOperand(dwords, ref opPos, endPos, out var dstBuf) ||
            !TryDecodeOperand(dwords, ref opPos, endPos, out var addr0))
        {
            return false;
        }

        TrackOperandUsage(addr0, state);

        DecodedOperand valOp;
        string wordIndexExpr;
        if (opcode == OpcodeStoreStructured)
        {
            if (!TryDecodeOperand(dwords, ref opPos, endPos, out var byteOffsetOp) ||
                !TryDecodeOperand(dwords, ref opPos, endPos, out valOp))
            {
                return false;
            }

            TrackOperandUsage(byteOffsetOp, state);
            var stride = state.StructuredUavStrides.TryGetValue(dstBuf.Index0, out var us) ? us : 4u;
            wordIndexExpr = $"(({FormatScalarUintExpr(addr0)} * {stride}u + {FormatScalarUintExpr(byteOffsetOp)}) / 4u)";
        }
        else
        {
            if (!TryDecodeOperand(dwords, ref opPos, endPos, out valOp))
            {
                return false;
            }

            wordIndexExpr = $"({FormatScalarUintExpr(addr0)} / 4u)";
        }

        TrackOperandUsage(valOp, state);
        var bufName = $"u{dstBuf.Index0}";
        var mask = dstBuf.WriteMask == 0 ? 0xFu : dstBuf.WriteMask;
        var valExpr = FormatFloat4Expr(valOp);
        var lane = 0u;
        for (var c = 0; c < 4; c++)
        {
            if ((mask & (1u << c)) == 0)
            {
                continue;
            }

            var comp = "xyzw"[c];
            var idx = lane == 0 ? wordIndexExpr : $"({wordIndexExpr} + {lane}u)";
            statements.Add($"{indent}{bufName}[{idx}] = bitcast<u32>(({valExpr}).{comp});");
            lane++;
        }

        return true;
    }

    private static bool TryDecodeOperand(uint[] dwords, ref int pos, int endPos, out DecodedOperand operand)
    {
        operand = default;
        if (pos >= endPos)
        {
            return false;
        }

        var token = dwords[pos++];
        var numComponents = token & 0x3u;
        var selectionMode = (token >> 2) & 0x3u;
        var writeMask = selectionMode == 0 ? (token >> 4) & 0xFu : 0xFu;
        var swizzle = selectionMode == 1 ? (token >> 4) & 0xFFu : 0xE4u;
        var selectComp = selectionMode == 2 ? (token >> 4) & 0x3u : 0u;
        var operandType = (token >> 12) & 0xFFu;
        var indexDim = (token >> 20) & 0x3u;
        var extended = (token & 0x80000000u) != 0;

        var negate = false;
        var abs = false;
        while (extended && pos < endPos)
        {
            var ext = dwords[pos++];
            if ((ext & 0x3Fu) == 1u) // operand modifier
            {
                var mod = (ext >> 6) & 0x3u;
                negate = (mod & 1u) != 0;
                abs = (mod & 2u) != 0;
            }

            extended = (ext & 0x80000000u) != 0;
        }

        uint index0 = 0;
        uint index1 = 0;
        if (indexDim >= 1)
        {
            if (pos >= endPos)
            {
                return false;
            }

            index0 = dwords[pos++];
        }

        if (indexDim >= 2)
        {
            if (pos >= endPos)
            {
                return false;
            }

            index1 = dwords[pos++];
        }

        var immediates = Array.Empty<uint>();
        if (operandType == OperandImmediate32)
        {
            var count = numComponents == 2 ? 4 : 1;
            if (pos + count > endPos)
            {
                return false;
            }

            immediates = new uint[count];
            for (var i = 0; i < count; i++)
            {
                immediates[i] = dwords[pos++];
            }
        }

        operand = new DecodedOperand(
            operandType,
            numComponents,
            selectionMode,
            writeMask,
            swizzle,
            selectComp,
            indexDim,
            index0,
            index1,
            immediates,
            negate,
            abs);
        return true;
    }

    private static void TrackOperandUsage(DecodedOperand op, BytecodeModuleState state)
    {
        TrackSystemInputOperand(op, state);
        switch (op.Type)
        {
            case OperandTemp:
                state.TempCount = Math.Max(state.TempCount, op.Index0 + 1);
                break;
            case OperandInput:
                state.InputRegisters.Add(op.Index0);
                break;
            case OperandOutput:
                state.OutputRegisters.Add(op.Index0);
                break;
            case OperandConstantBuffer:
                if (!state.ConstantBufferSizes.TryGetValue(op.Index0, out var cur) || op.Index1 + 1 > cur)
                {
                    state.ConstantBufferSizes[op.Index0] = op.Index1 + 1;
                }

                break;
        }
    }

    private static void TrackSystemInputOperand(DecodedOperand op, BytecodeModuleState state)
    {
        switch (op.Type)
        {
            case OperandThreadId:
                state.UsesThreadId = true;
                break;
            case OperandThreadGroupId:
                state.UsesThreadGroupId = true;
                break;
            case OperandThreadIdInGroup:
                state.UsesThreadIdInGroup = true;
                break;
            case OperandThreadIdInGroupFlattened:
                state.UsesThreadIdInGroupFlattened = true;
                break;
        }
    }

    private static string FormatDestinationName(DecodedOperand dst)
    {
        return dst.Type switch
        {
            OperandTemp => $"r{dst.Index0}",
            OperandOutput => $"o{dst.Index0}",
            _ => $"r{dst.Index0}"
        };
    }

    private static void EmitMaskedAssign(
        DecodedOperand dst,
        string rhsVec4,
        bool saturate,
        string indent,
        List<string> statements)
    {
        if (dst.Type == OperandNull)
        {
            return;
        }

        var value = saturate ? $"clamp({rhsVec4}, vec4<f32>(0.0), vec4<f32>(1.0))" : rhsVec4;
        var dstName = FormatDestinationName(dst);
        var mask = dst.WriteMask == 0 ? 0xFu : dst.WriteMask;
        if (mask == 0xFu)
        {
            statements.Add($"{indent}{dstName} = {value};");
            return;
        }

        var maskChars = MaskToChars(mask);
        statements.Add($"{indent}{dstName}.{maskChars} = ({value}).{maskChars};");
    }

    private static string FormatFloat4Expr(DecodedOperand op)
    {
        string baseExpr;
        if (op.Type == OperandImmediate32)
        {
            if (op.Immediates.Length == 1)
            {
                var f = FormatFloatLiteral(op.Immediates[0]);
                baseExpr = $"vec4<f32>({f}, {f}, {f}, {f})";
            }
            else
            {
                baseExpr = $"vec4<f32>({FormatFloatLiteral(op.Immediates[0])}, {FormatFloatLiteral(op.Immediates[1])}, {FormatFloatLiteral(op.Immediates[2])}, {FormatFloatLiteral(op.Immediates[3])})";
            }
        }
        else
        {
            var raw = op.Type switch
            {
                OperandTemp => $"r{op.Index0}",
                OperandInput => $"v{op.Index0}",
                OperandOutput => $"o{op.Index0}",
                OperandConstantBuffer => $"cb{op.Index0}.data[{op.Index1}u]",
                OperandThreadId => "bitcast<vec4<f32>>(vec4<u32>(vThreadID, 0u))",
                OperandThreadGroupId => "bitcast<vec4<f32>>(vec4<u32>(vThreadGroupID, 0u))",
                OperandThreadIdInGroup => "bitcast<vec4<f32>>(vec4<u32>(vThreadIDInGroup, 0u))",
                OperandThreadIdInGroupFlattened => "bitcast<vec4<f32>>(vec4<u32>(vThreadIDInGroupFlattened, 0u, 0u, 0u))",
                _ => "vec4<f32>(0.0)"
            };

            if (op.SelectionMode == 1)
            {
                var sw = SwizzleToChars(op.Swizzle);
                baseExpr = sw == "xyzw" ? raw : $"({raw}).{sw}";
            }
            else if (op.SelectionMode == 2)
            {
                var c = "xyzw"[(int)(op.SelectComponent & 3u)];
                baseExpr = $"vec4<f32>(({raw}).{c})";
            }
            else
            {
                baseExpr = raw;
            }
        }

        if (op.Abs)
        {
            baseExpr = $"abs({baseExpr})";
        }

        if (op.Negate)
        {
            baseExpr = $"(-({baseExpr}))";
        }

        return baseExpr;
    }

    private static string FormatScalarUintExpr(DecodedOperand op)
    {
        if (op.Type == OperandImmediate32 && op.Immediates.Length > 0)
        {
            return $"{op.Immediates[0]}u";
        }

        return $"bitcast<u32>(({FormatFloat4Expr(op)}).x)";
    }

    private static string FormatFloatLiteral(uint bits)
    {
        var f = BitConverter.UInt32BitsToSingle(bits);
        if (float.IsNaN(f) || float.IsInfinity(f))
        {
            return $"bitcast<f32>({bits}u)";
        }

        var text = f.ToString("R", CultureInfo.InvariantCulture);
        if (!text.Contains('.') && !text.Contains('E') && !text.Contains('e'))
        {
            text += ".0";
        }

        return text;
    }

    private static string MaskToChars(uint mask)
    {
        var sb = new StringBuilder(4);
        if ((mask & 1u) != 0) sb.Append('x');
        if ((mask & 2u) != 0) sb.Append('y');
        if ((mask & 4u) != 0) sb.Append('z');
        if ((mask & 8u) != 0) sb.Append('w');
        return sb.Length > 0 ? sb.ToString() : "xyzw";
    }

    private static string SwizzleToChars(uint swizzle)
    {
        var chars = new char[4];
        for (var i = 0; i < 4; i++)
        {
            chars[i] = "xyzw"[(int)((swizzle >> (i * 2)) & 3u)];
        }

        return new string(chars);
    }

    private static string EmitWgslModule(
        DxShaderDescriptor descriptor,
        ProGpuDirectXShaderBytecodeInfo info,
        BytecodeModuleState state,
        List<string> statements)
    {
        var sb = new StringBuilder();
        var stage = descriptor.Stage;
        var layoutMode = descriptor.BindingLayoutMode ?? DxBindingLayoutMode.Flat512;
        var entryPoint = string.IsNullOrWhiteSpace(descriptor.EntryPoint) ? "main" : descriptor.EntryPoint;

        foreach (var (slot, vecCount) in state.ConstantBufferSizes.OrderBy(k => k.Key))
        {
            var binding = ProGpuDirectXNativeBindingMap.GetConstantBufferBindingForLayout(stage, slot, layoutMode);
            sb.Append($"struct DxbcCb{slot} {{ data: array<vec4<f32>, {Math.Max(1u, vecCount)}>, }};\n");
            sb.Append($"@group(0) @binding({binding}) var<uniform> cb{slot}: DxbcCb{slot};\n\n");
        }

        foreach (var (slot, dim) in state.TextureResourceDims.OrderBy(k => k.Key))
        {
            var binding = ProGpuDirectXNativeBindingMap.GetShaderResourceBindingForLayout(stage, slot, layoutMode);
            var wgslTex = dim switch
            {
                2 => "texture_1d<f32>",
                4 => "texture_3d<f32>",
                5 => "texture_cube<f32>",
                7 => "texture_2d_array<f32>",
                _ => "texture_2d<f32>"
            };
            sb.Append($"@group(0) @binding({binding}) var t{slot}: {wgslTex};\n");
        }

        foreach (var slot in state.RawSrvSlots.Union(state.StructuredSrvStrides.Keys).OrderBy(k => k))
        {
            var binding = ProGpuDirectXNativeBindingMap.GetShaderResourceBindingForLayout(stage, slot, layoutMode);
            sb.Append($"@group(0) @binding({binding}) var<storage, read> t{slot}: array<u32>;\n");
        }

        foreach (var slot in state.RawUavSlots.Union(state.StructuredUavStrides.Keys).OrderBy(k => k))
        {
            var binding = ProGpuDirectXNativeBindingMap.GetNativeBinding(stage, ProGpuDirectXBindingKind.UnorderedAccessView, slot, layoutMode);
            sb.Append($"@group(0) @binding({binding}) var<storage, read_write> u{slot}: array<u32>;\n");
        }

        foreach (var slot in state.SamplerSlots.OrderBy(k => k))
        {
            var binding = ProGpuDirectXNativeBindingMap.GetSamplerBindingForLayout(stage, slot, layoutMode);
            sb.Append($"@group(0) @binding({binding}) var s{slot}: sampler;\n");
        }

        var inputMap = info.InputSignature.ToDictionary(p => p.Register);
        var outputMap = info.OutputSignature.ToDictionary(p => p.Register);
        var orderedInputs = state.InputRegisters.Union(inputMap.Keys).OrderBy(r => r).ToList();
        var orderedOutputs = state.OutputRegisters.Union(outputMap.Keys).OrderBy(r => r).ToList();

        if (stage != DxShaderStage.Compute && orderedOutputs.Count > 0)
        {
            sb.Append("struct DxbcOutput {\n");
            foreach (var reg in orderedOutputs)
            {
                var attr = GetOutputAttribute(stage, reg, outputMap);
                var wgslType = GetSignatureWgslType(outputMap.TryGetValue(reg, out var sig) ? sig : null);
                sb.Append($"    {attr} o{reg}: {wgslType},\n");
            }

            sb.Append("};\n\n");
        }

        switch (stage)
        {
            case DxShaderStage.Vertex:
                sb.Append("@vertex\n");
                break;
            case DxShaderStage.Pixel:
                sb.Append("@fragment\n");
                break;
            case DxShaderStage.Compute:
                sb.Append($"@compute @workgroup_size({state.ThreadGroupSize.X}, {state.ThreadGroupSize.Y}, {state.ThreadGroupSize.Z})\n");
                break;
        }

        sb.Append($"fn {entryPoint}(");
        var paramList = new List<string>();
        if (stage == DxShaderStage.Compute)
        {
            if (state.UsesThreadId)
            {
                paramList.Add("@builtin(global_invocation_id) vThreadID: vec3<u32>");
            }

            if (state.UsesThreadGroupId)
            {
                paramList.Add("@builtin(workgroup_id) vThreadGroupID: vec3<u32>");
            }

            if (state.UsesThreadIdInGroup)
            {
                paramList.Add("@builtin(local_invocation_id) vThreadIDInGroup: vec3<u32>");
            }

            if (state.UsesThreadIdInGroupFlattened)
            {
                paramList.Add("@builtin(local_invocation_index) vThreadIDInGroupFlattened: u32");
            }
        }
        else
        {
            foreach (var reg in orderedInputs)
            {
                var attr = GetInputAttribute(stage, reg, inputMap);
                var wgslType = GetSignatureWgslType(inputMap.TryGetValue(reg, out var sig) ? sig : null);
                paramList.Add($"{attr} in_v{reg}: {wgslType}");
            }
        }

        sb.Append(string.Join(", ", paramList)).Append(')');
        if (stage != DxShaderStage.Compute && orderedOutputs.Count > 0)
        {
            sb.Append(" -> DxbcOutput");
        }

        sb.Append(" {\n");

        for (var t = 0u; t < state.TempCount; t++)
        {
            sb.Append($"    var r{t}: vec4<f32> = vec4<f32>(0.0);\n");
        }

        if (stage != DxShaderStage.Compute)
        {
            foreach (var reg in orderedInputs)
            {
                var sig = inputMap.TryGetValue(reg, out var p) ? p : null;
                sb.Append($"    var v{reg}: vec4<f32> = {WidenInputToVec4($"in_v{reg}", sig)};\n");
            }

            foreach (var reg in orderedOutputs)
            {
                sb.Append($"    var o{reg}: vec4<f32> = vec4<f32>(0.0);\n");
            }
        }

        for (var i = 0; i < statements.Count; i++)
        {
            sb.Append(statements[i]).Append('\n');
        }

        if (stage != DxShaderStage.Compute && orderedOutputs.Count > 0)
        {
            sb.Append("    ").Append(EmitReturnStatement(stage, info, state)).Append('\n');
        }

        sb.Append("}\n");
        return sb.ToString();
    }

    private static string EmitReturnStatement(
        DxShaderStage stage,
        ProGpuDirectXShaderBytecodeInfo info,
        BytecodeModuleState state)
    {
        if (stage == DxShaderStage.Compute)
        {
            return "return;";
        }

        var outputMap = info.OutputSignature.ToDictionary(p => p.Register);
        var orderedOutputs = state.OutputRegisters.Union(outputMap.Keys).OrderBy(r => r).ToList();
        if (orderedOutputs.Count == 0)
        {
            return "return;";
        }

        var sb = new StringBuilder();
        sb.Append("return DxbcOutput(");
        for (var i = 0; i < orderedOutputs.Count; i++)
        {
            if (i != 0)
            {
                sb.Append(", ");
            }

            var reg = orderedOutputs[i];
            var sig = outputMap.TryGetValue(reg, out var p) ? p : null;
            sb.Append(NarrowVec4ToOutput($"o{reg}", sig));
        }

        sb.Append(");");
        return sb.ToString();
    }

    private static string GetInputAttribute(
        DxShaderStage stage,
        uint register,
        Dictionary<uint, DxShaderSignatureParameter> inputMap)
    {
        if (inputMap.TryGetValue(register, out var sig))
        {
            if (sig.SystemValueType == 1 || sig.SemanticName.Equals("SV_Position", StringComparison.OrdinalIgnoreCase))
            {
                return "@builtin(position)";
            }

            if (sig.SystemValueType == 6 || sig.SemanticName.Equals("SV_VertexID", StringComparison.OrdinalIgnoreCase))
            {
                return "@builtin(vertex_index)";
            }

            if (sig.SystemValueType == 8 || sig.SemanticName.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase))
            {
                return "@builtin(instance_index)";
            }
        }

        return $"@location({register})";
    }

    private static string GetOutputAttribute(
        DxShaderStage stage,
        uint register,
        Dictionary<uint, DxShaderSignatureParameter> outputMap)
    {
        if (outputMap.TryGetValue(register, out var sig))
        {
            if (sig.SystemValueType == 1 || sig.SemanticName.Equals("SV_Position", StringComparison.OrdinalIgnoreCase))
            {
                return "@builtin(position)";
            }

            if (sig.SemanticName.StartsWith("SV_Target", StringComparison.OrdinalIgnoreCase))
            {
                return $"@location({sig.SemanticIndex})";
            }
        }

        return stage == DxShaderStage.Vertex && register == 0 && outputMap.Count == 0
            ? "@builtin(position)"
            : $"@location({register})";
    }

    private static string GetSignatureWgslType(DxShaderSignatureParameter? sig)
    {
        if (sig is null)
        {
            return "vec4<f32>";
        }

        if (sig.SystemValueType is 6 or 8 ||
            sig.SemanticName.Equals("SV_VertexID", StringComparison.OrdinalIgnoreCase) ||
            sig.SemanticName.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase))
        {
            return "u32";
        }

        if (sig.SystemValueType == 1 || sig.SemanticName.Equals("SV_Position", StringComparison.OrdinalIgnoreCase))
        {
            return "vec4<f32>";
        }

        var count = CountMaskBits(sig.Mask);
        var scalar = sig.ComponentType switch
        {
            1 => "u32",
            2 => "i32",
            _ => "f32"
        };
        return count switch
        {
            1 => scalar,
            2 => $"vec2<{scalar}>",
            3 => $"vec3<{scalar}>",
            _ => $"vec4<{scalar}>"
        };
    }

    private static string WidenInputToVec4(string expr, DxShaderSignatureParameter? sig)
    {
        var wgslType = GetSignatureWgslType(sig);
        return wgslType switch
        {
            "f32" => $"vec4<f32>({expr}, 0.0, 0.0, 1.0)",
            "vec2<f32>" => $"vec4<f32>({expr}, 0.0, 1.0)",
            "vec3<f32>" => $"vec4<f32>({expr}, 1.0)",
            "u32" => $"vec4<f32>(bitcast<f32>({expr}), 0.0, 0.0, 0.0)",
            "i32" => $"vec4<f32>(bitcast<f32>({expr}), 0.0, 0.0, 0.0)",
            "vec2<u32>" or "vec2<i32>" => $"vec4<f32>(bitcast<vec2<f32>>({expr}), 0.0, 0.0)",
            "vec3<u32>" or "vec3<i32>" => $"vec4<f32>(bitcast<vec3<f32>>({expr}), 0.0)",
            "vec4<u32>" or "vec4<i32>" => $"bitcast<vec4<f32>>({expr})",
            _ => expr
        };
    }

    private static string NarrowVec4ToOutput(string expr, DxShaderSignatureParameter? sig)
    {
        var wgslType = GetSignatureWgslType(sig);
        return wgslType switch
        {
            "f32" => $"{expr}.x",
            "vec2<f32>" => $"{expr}.xy",
            "vec3<f32>" => $"{expr}.xyz",
            "u32" => $"bitcast<u32>({expr}.x)",
            "i32" => $"bitcast<i32>({expr}.x)",
            "vec2<u32>" => $"bitcast<vec2<u32>>({expr}.xy)",
            "vec2<i32>" => $"bitcast<vec2<i32>>({expr}.xy)",
            "vec3<u32>" => $"bitcast<vec3<u32>>({expr}.xyz)",
            "vec3<i32>" => $"bitcast<vec3<i32>>({expr}.xyz)",
            "vec4<u32>" => $"bitcast<vec4<u32>>({expr})",
            "vec4<i32>" => $"bitcast<vec4<i32>>({expr})",
            _ => expr
        };
    }

    private static int CountMaskBits(uint mask)
    {
        var bits = 0;
        for (var i = 0; i < 4; i++)
        {
            if ((mask & (1u << i)) != 0)
            {
                bits++;
            }
        }

        return bits == 0 ? 4 : bits;
    }

    private static string Indent(int level)
    {
        return new string(' ', level * 4);
    }
}
