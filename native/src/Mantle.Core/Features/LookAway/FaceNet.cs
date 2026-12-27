using System;
using System.Collections.Generic;
using System.Numerics;

namespace Mantle.Core.Features.LookAway;

/// <summary>
/// Runs the look-away face model: MediaPipe's BlazeFace short range, a fixed chain of nine simple layer kinds
/// (Model/LICENCE.md says where the file comes from). Plain C# on <see cref="Vector{T}"/>, one thread, no package.
/// Everything is set up once: a run allocates nothing.
///
/// Pictures are held row by row with each pixel's channels together, padded up to whole vectors
/// (<see cref="Pitch"/>), so a layer never needs a loop for the leftovers.
/// </summary>
internal sealed partial class FaceNet
{
    /// <summary>The model looks at a square of this many pixels.</summary>
    public const int Side = 128;

    /// <summary>Boxes it answers with, and the numbers in each: x, y, width, height, then six points.</summary>
    public const int Boxes = 896, Numbers = 16;

    private static readonly int V = Vector<float>.Count;

    private readonly Layer[] _layers;
    private readonly List<float[]> _memory = [];
    private readonly float[] _input, _boxes, _scores;

    /// <summary>The picture goes here: Side x Side pixels, <see cref="Pitch"/>(3) numbers each, -1 to 1.</summary>
    public Span<float> Input => _input.AsSpan(0, Side * Side * Pitch(3));

    public ReadOnlySpan<float> BoxNumbers => _boxes.AsSpan(0, Boxes * Numbers);

    public ReadOnlySpan<float> Scores => _scores.AsSpan(0, Boxes);

    /// <summary>What a run needs besides the weights, in bytes.</summary>
    public long WorkingBytes { get { long n = 0; foreach (float[] m in _memory) n += m.Length * 4L; return n; } }

    /// <summary>Numbers between two pixels of a picture with this many channels.</summary>
    public static int Pitch(int channels) => (channels + V - 1) / V * V;

    /// <summary>Forgets the last picture and everything worked out from it.</summary>
    public void Forget() { foreach (float[] m in _memory) Array.Clear(m); }

    public void Run() { foreach (Layer l in _layers) l.Run(); }

    /// <summary>Builds the chain from the model file. Throws <see cref="FaceModelException"/> when it is not the shape we run.</summary>
    public FaceNet(ReadOnlyMemory<byte> file)
    {
        var model = new TfLite(file);
        int n = model.Tensors.Length;
        // the weights are stored as half floats behind a "dequantize" step each: read once, here
        var weights = new float[n][];
        for (int i = 0; i < n; i++) if (model.Tensors[i].Type == TfLite.Float32 && model.Tensors[i].Data.Length > 0) weights[i] = model.Floats(i);
        var steps = new List<TfLite.Op>();
        foreach (TfLite.Op op in model.Ops)
        {
            if (op.Code == TfLite.Dequantize) weights[op.Outputs[0]] = model.Floats(op.Inputs[0]);
            else steps.Add(op);
        }

        // who reads each picture last: its memory is used again after that
        var lastUse = new int[n];
        Array.Fill(lastUse, -1);
        for (int s = 0; s < steps.Count; s++) foreach (int t in steps[s].Inputs) lastUse[t] = s;
        foreach (int t in model.Outputs) lastUse[t] = int.MaxValue;

        var at = new float[n][];
        var free = new List<float[]>();
        float[] Take(int size)
        {
            float[]? best = null;
            foreach (float[] f in free) if (f.Length >= size && (best is null || f.Length < best.Length)) best = f;
            if (best is not null) { free.Remove(best); return best; }
            var made = new float[size];
            _memory.Add(made);
            return made;
        }

        if (model.Inputs.Length != 1 || !Is(model.Tensors[model.Inputs[0]].Shape, 1, Side, Side, 3)) throw Bad("its input is not one 128 x 128 colour picture");
        at[model.Inputs[0]] = _input = Take(Side * Side * Pitch(3));

        var layers = new List<Layer>();
        for (int s = 0; s < steps.Count; s++)
        {
            TfLite.Op op = steps[s];
            int o = op.Outputs[0], a = op.Inputs[0];
            int[] ins = model.Tensors[a].Shape, outs = model.Tensors[o].Shape;
            int size = Size(outs);
            float[] from = at[a] ?? throw Bad("a layer comes before what it reads");
            switch (op.Code)
            {
                case TfLite.Conv:
                case TfLite.Depthwise:
                {
                    int[] k = model.Tensors[op.Inputs[1]].Shape;
                    float[] w = weights[op.Inputs[1]] ?? throw Bad("a layer has no weights"), bias = weights[op.Inputs[2]] ?? throw Bad("a layer has no weights");
                    int strideX = op.Int(1, 1), strideY = op.Int(2, 1);
                    bool same = op.Byte(0, 0) == 0;
                    if (op.Byte(op.Code == TfLite.Conv ? 3 : 4, 0) != 0) throw Bad("a layer has an activation built in");
                    var g = new Grid(ins[1], ins[2], ins[3], outs[1], outs[2], outs[3], k[1], k[2], strideY, strideX, same);
                    at[o] = Take(size);
                    if (op.Code == TfLite.Conv)
                    {
                        if (k[0] != outs[3] || k[3] != ins[3]) throw Bad("a layer's weights do not fit it");
                        layers.Add(new ConvLayer(g, w, bias, from, at[o]));
                    }
                    else
                    {
                        if (op.Int(3, 1) != 1 || k[3] != ins[3] || outs[3] != ins[3]) throw Bad("a layer's weights do not fit it");
                        layers.Add(new DepthwiseLayer(g, w, bias, from, at[o]));
                    }
                    break;
                }
                case TfLite.Relu:
                    if (lastUse[a] != s) throw Bad("a picture is read again after its activation");
                    at[o] = from; at[a] = null!;
                    layers.Add(new ReluLayer(from, size));
                    continue;   // the memory lives on as the output
                case TfLite.Add:
                {
                    if (!ins.AsSpan().SequenceEqual(model.Tensors[op.Inputs[1]].Shape) || op.Byte(0, 0) != 0) throw Bad("two pictures of different size are added");
                    at[o] = Take(size);
                    layers.Add(new AddLayer(from, at[op.Inputs[1]], at[o], size));
                    break;
                }
                case TfLite.Pad:
                {
                    int[] pads = model.Ints(op.Inputs[1]);
                    if (pads.Length != 8) throw Bad("a padding layer is not one we know");
                    for (int i = 0; i < 7; i++) if (pads[i] != 0) throw Bad("a padding layer adds more than channels at the end");
                    at[o] = Take(size);
                    layers.Add(new ChannelPadLayer(from, ins[3], at[o], outs[3], ins[1] * ins[2]));
                    break;
                }
                case TfLite.MaxPool:
                    if (op.Int(1, 0) != 2 || op.Int(2, 0) != 2 || op.Int(3, 0) != 2 || op.Int(4, 0) != 2 || outs[1] * 2 != ins[1] || outs[2] * 2 != ins[2]) throw Bad("a pooling layer is not 2 x 2");
                    at[o] = Take(size);
                    layers.Add(new MaxPoolLayer(from, ins[2], at[o], outs[1], outs[2], Pitch(outs[3])));
                    break;
                case TfLite.Reshape:   // from here on the numbers stand without the padding
                    at[o] = Take(size);
                    layers.Add(new PackLayer(from, ins[3], at[o], ins[1] * ins[2]));
                    break;
                case TfLite.Concat:
                {
                    if (op.Int(0, 0) != 1 || op.Inputs.Length != 2) throw Bad("the end of the model is not one we know");
                    at[o] = Take(size);
                    int first = Size(ins);
                    layers.Add(new JoinLayer(from, first, at[op.Inputs[1]], size - first, at[o]));
                    break;
                }
                default: throw Bad("it has a layer of a kind we do not run (" + op.Code + ")");
            }
            foreach (int t in op.Inputs)
                if (lastUse[t] == s && at[t] is { } done) { free.Add(done); at[t] = null!; }
        }

        float[]? boxes = null, scores = null;
        foreach (int t in model.Outputs)
        {
            int[] shape = model.Tensors[t].Shape;
            if (Is(shape, 1, Boxes, Numbers)) boxes = at[t];
            else if (Is(shape, 1, Boxes, 1)) scores = at[t];
        }
        _boxes = boxes ?? throw Bad("it does not answer with boxes");
        _scores = scores ?? throw Bad("it does not answer with scores");
        _layers = layers.ToArray();
    }

    /// <summary>Numbers a tensor takes: pictures (four sizes) are padded per pixel, everything else is not.</summary>
    private static int Size(int[] shape)
    {
        if (shape.Length == 4) return checked(shape[1] * shape[2] * Pitch(shape[3]));
        int n = 1;
        foreach (int d in shape) n = checked(n * d);
        return n;
    }

    private static bool Is(int[] shape, params int[] want) => shape.AsSpan().SequenceEqual(want);

    private static FaceModelException Bad(string why) => new("the face model is not the one Mantle runs: " + why);
}
