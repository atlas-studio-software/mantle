using System;
using System.Buffers.Binary;

namespace Mantle.Core.Features.LookAway;

/// <summary>
/// Reads a TensorFlow Lite file (a FlatBuffer): its tensors, its layers and their settings. Only what
/// <see cref="FaceNet"/> needs. Every read is bounds-checked, and a file that does not add up throws.
/// </summary>
internal sealed class TfLite
{
    // layer kinds (BuiltinOperator) and number kinds (TensorType) in TensorFlow Lite's schema
    public const int Add = 0, Concat = 2, Conv = 3, Depthwise = 4, Dequantize = 6, MaxPool = 17, Relu = 19, Reshape = 22, Pad = 34;
    public const int Float32 = 0, Float16 = 1, Int32 = 2;

    public readonly record struct Tensor(int[] Shape, int Type, ReadOnlyMemory<byte> Data);

    private readonly ReadOnlyMemory<byte> _file;

    public Tensor[] Tensors { get; }
    public Op[] Ops { get; }
    public int[] Inputs { get; }
    public int[] Outputs { get; }

    public TfLite(ReadOnlyMemory<byte> file)
    {
        _file = file;
        try
        {
            if (file.Length < 8 || !file.Span.Slice(4, 4).SequenceEqual("TFL3"u8)) throw new FaceModelException("the face model is not a TensorFlow Lite file");
            int root = Follow(0);
            int[] codes = Tables(root, 1);
            for (int i = 0; i < codes.Length; i++)
            {
                int old = Field(codes[i], 0), now = Field(codes[i], 3);
                codes[i] = Math.Max(old == 0 ? 0 : (sbyte)_file.Span[old], now == 0 ? 0 : Int(now));
            }
            int[] graphs = Tables(root, 2), buffers = Tables(root, 4);
            if (graphs.Length != 1) throw new FaceModelException("the face model has more than one part");
            int g = graphs[0];
            int[] tensors = Tables(g, 0), ops = Tables(g, 3);
            Inputs = IntList(g, 1);
            Outputs = IntList(g, 2);
            Tensors = new Tensor[tensors.Length];
            for (int i = 0; i < tensors.Length; i++)
            {
                int t = tensors[i], type = Field(t, 1), buffer = Field(t, 2);
                (int at, int n) = List(buffers[buffer == 0 ? 0 : Int(buffer)], 0);
                Tensors[i] = new Tensor(IntList(t, 0), type == 0 ? 0 : _file.Span[type], _file.Slice(at, n));
            }
            Ops = new Op[ops.Length];
            for (int i = 0; i < ops.Length; i++)
            {
                int code = Field(ops[i], 0), options = Field(ops[i], 4);
                Ops[i] = new Op(this, codes[code == 0 ? 0 : Int(code)], IntList(ops[i], 1), IntList(ops[i], 2), options == 0 ? 0 : Follow(options));
            }
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            throw new FaceModelException("the face model file is damaged", e);
        }
    }

    /// <summary>A tensor's numbers, half floats widened.</summary>
    public float[] Floats(int tensor)
    {
        Tensor t = Tensors[tensor];
        ReadOnlySpan<byte> d = t.Data.Span;
        float[] r;
        if (t.Type == Float16)
        {
            r = new float[d.Length / 2];
            for (int i = 0; i < r.Length; i++) r[i] = (float)BinaryPrimitives.ReadHalfLittleEndian(d[(i * 2)..]);
        }
        else if (t.Type == Float32)
        {
            r = new float[d.Length / 4];
            for (int i = 0; i < r.Length; i++) r[i] = BinaryPrimitives.ReadSingleLittleEndian(d[(i * 4)..]);
        }
        else throw new FaceModelException("the face model has weights of a kind we do not read");
        return r;
    }

    public int[] Ints(int tensor)
    {
        ReadOnlySpan<byte> d = Tensors[tensor].Data.Span;
        if (Tensors[tensor].Type != Int32) throw new FaceModelException("the face model has settings of a kind we do not read");
        var r = new int[d.Length / 4];
        for (int i = 0; i < r.Length; i++) r[i] = BinaryPrimitives.ReadInt32LittleEndian(d[(i * 4)..]);
        return r;
    }

    /// <summary>One layer: its kind, what it reads and writes, and its settings by their place in the schema.</summary>
    public sealed class Op(TfLite file, int code, int[] inputs, int[] outputs, int options)
    {
        public int Code => code;
        public int[] Inputs => inputs;
        public int[] Outputs => outputs;

        public int Int(int field, int otherwise) { int at = At(field); return at == 0 ? otherwise : file.Int(at); }

        public int Byte(int field, int otherwise) { int at = At(field); return at == 0 ? otherwise : (sbyte)file._file.Span[at]; }

        private int At(int field) => options == 0 ? 0 : file.Field(options, field);
    }

    /* ---- FlatBuffer: a table points back at a list of where its fields are ---- */

    private int Int(int at) => BinaryPrimitives.ReadInt32LittleEndian(_file.Span[at..]);

    private int Follow(int at) => checked(at + Int(at));

    private int Field(int table, int index)
    {
        int fields = checked(table - Int(table)), entry = 4 + index * 2;
        if (entry >= BinaryPrimitives.ReadUInt16LittleEndian(_file.Span[fields..])) return 0;
        int at = BinaryPrimitives.ReadUInt16LittleEndian(_file.Span[(fields + entry)..]);
        return at == 0 ? 0 : table + at;
    }

    private (int At, int Count) List(int table, int index)
    {
        int f = Field(table, index);
        if (f == 0) return (0, 0);
        int at = Follow(f);
        return (at + 4, Int(at));
    }

    private int[] IntList(int table, int index)
    {
        (int at, int n) = List(table, index);
        ReadOnlySpan<byte> d = _file.Span.Slice(at, checked(n * 4));
        var r = new int[n];
        for (int i = 0; i < n; i++) r[i] = BinaryPrimitives.ReadInt32LittleEndian(d[(i * 4)..]);
        return r;
    }

    private int[] Tables(int table, int index)
    {
        (int at, int n) = List(table, index);
        _ = _file.Slice(at, checked(n * 4));
        var r = new int[n];
        for (int i = 0; i < n; i++) r[i] = Follow(at + i * 4);
        return r;
    }
}
