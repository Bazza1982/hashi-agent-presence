using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using NAudio.Wave;

namespace Hashiko.Presence;

public sealed record PttCapture(string InteractionId, byte[] WavBytes, int DurationMs);

/// <summary>One press-to-talk capture.  WAV/PCM keeps the HASHI voice path
/// dependency-free and lets the existing STT boundary choose its provider.</summary>
internal sealed class PttRecorder : IDisposable
{
    private readonly object _gate = new();
    private WaveInEvent? _input;
    private WaveFileWriter? _writer;
    private MemoryStream? _stream;
    private Stopwatch? _clock;
    private string _interactionId = "";
    private TaskCompletionSource<PttCapture?>? _completion;

    public bool IsRecording { get { lock (_gate) return _input != null; } }

    public string Start()
    {
        lock (_gate)
        {
            if (_input != null) throw new InvalidOperationException("PTT recording is already active");
            _interactionId = Guid.NewGuid().ToString("N");
            _stream = new MemoryStream();
            _input = new WaveInEvent
            {
                DeviceNumber = 0,
                WaveFormat = new WaveFormat(16000, 16, 1),
                BufferMilliseconds = 50
            };
            _writer = new WaveFileWriter(_stream, _input.WaveFormat);
            _completion = new TaskCompletionSource<PttCapture?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _input.DataAvailable += OnDataAvailable;
            _input.RecordingStopped += OnRecordingStopped;
            _clock = Stopwatch.StartNew();
            try
            {
                _input.StartRecording();
                return _interactionId;
            }
            catch
            {
                Finish(null);
                throw;
            }
        }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(sender, _input) || _writer == null || e.BytesRecorded <= 0) return;
            _writer.Write(e.Buffer, 0, e.BytesRecorded);
            _writer.Flush();
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        PttCapture? capture = null;
        lock (_gate)
        {
            if (!ReferenceEquals(sender, _input)) return;
            if (e.Exception == null && _stream != null && _writer != null)
            {
                _writer.Flush();
                _writer.Dispose();
                _writer = null;
                capture = new PttCapture(
                    _interactionId,
                    _stream.ToArray(),
                    (int)Math.Max(0, _clock?.ElapsedMilliseconds ?? 0));
            }
        }
        Finish(capture, sender);
    }

    public async Task<PttCapture?> StopAsync()
    {
        Task<PttCapture?> task;
        lock (_gate)
        {
            if (_input == null || _completion == null) return null;
            task = _completion.Task;
            try { _input.StopRecording(); }
            catch { Finish(null); }
        }
        try { return await task.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (TimeoutException) { Finish(null); return null; }
    }

    private void Finish(PttCapture? capture, object? expectedInput = null)
    {
        TaskCompletionSource<PttCapture?>? completion;
        lock (_gate)
        {
            if (expectedInput != null && !ReferenceEquals(expectedInput, _input)) return;
            completion = _completion;
            _completion = null;
            var input = _input;
            _input = null;
            if (input != null)
            { input.DataAvailable -= OnDataAvailable; input.RecordingStopped -= OnRecordingStopped; }
            try { input?.Dispose(); } catch { }
            try { _writer?.Dispose(); } catch { }
            try { _stream?.Dispose(); } catch { }
            _input = null;
            _writer = null;
            _stream = null;
            _clock = null;
            _interactionId = "";
        }
        completion?.TrySetResult(capture);
    }

    public void Cancel() => Finish(null);
    public void Dispose() => Cancel();
}
