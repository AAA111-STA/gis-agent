using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace GisAgent.ArcMap
{
    // Windows ConPTY. Each terminal owns a process job and independent pipe pumps.
    internal sealed class PseudoTerminal : IDisposable
    {
        private IntPtr console, process, job;
        private FileStream input, output;
        private readonly BlockingCollection<byte[]> writes = new BlockingCollection<byte[]>(256);
        private int disposed;
        internal event Action<string> Output;
        internal event Action<int> Exited;
        internal bool Running => disposed == 0 && process != IntPtr.Zero && WaitForSingleObject(process, 0) == 258;
        internal int ProcessId { get; private set; }

        internal void Start(string executable, string arguments, string directory, int columns, int rows, IDictionary<string, string> variables = null)
        {
            IntPtr readInput = IntPtr.Zero, writeInput = IntPtr.Zero, readOutput = IntPtr.Zero, writeOutput = IntPtr.Zero, attributes = IntPtr.Zero, environment = IntPtr.Zero;
            var startup = new StartupInfoEx(); var created = new ProcessInfo();
            try {
                Check(CreatePipe(out readInput, out writeInput, IntPtr.Zero, 0));
                Check(CreatePipe(out readOutput, out writeOutput, IntPtr.Zero, 0));
                var result = CreatePseudoConsole(new Coord(columns, rows), readInput, writeOutput, 0, out console);
                if (result < 0) Marshal.ThrowExceptionForHR(result);
                Close(ref readInput); Close(ref writeOutput);
                input = new FileStream(new SafeFileHandle(writeInput, true), FileAccess.Write); writeInput = IntPtr.Zero;
                output = new FileStream(new SafeFileHandle(readOutput, true), FileAccess.Read); readOutput = IntPtr.Zero;
                IntPtr size = IntPtr.Zero; InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
                attributes = Marshal.AllocHGlobal(size); Check(InitializeProcThreadAttributeList(attributes, 1, 0, ref size));
                Check(UpdateProcThreadAttribute(attributes, 0, (IntPtr)0x00020016, console, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero));
                startup.Startup.cb = Marshal.SizeOf(typeof(StartupInfoEx)); startup.Attributes = attributes;
                var values = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables()) values[(string)entry.Key] = (string)entry.Value;
                values["TERM"] = "xterm-256color"; values["COLORTERM"] = "truecolor"; values["LANG"] = "zh_CN.UTF-8";
                if (variables != null) foreach (var value in variables) { if (value.Value == null) values.Remove(value.Key); else values[value.Key] = value.Value; }
                environment = Marshal.StringToHGlobalUni(string.Join("\0", values.Select(item => item.Key + "=" + item.Value)) + "\0\0");
                Check(CreateProcess(executable, new StringBuilder("\"" + executable + "\" " + arguments), IntPtr.Zero, IntPtr.Zero, false,
                    0x00080000 | 0x00000400 | 0x00000004, environment, directory, ref startup, out created));
                process = created.Process;
                ProcessId = unchecked((int)created.ProcessId);
                job = CreateJobObject(IntPtr.Zero, null); Check(job != IntPtr.Zero);
                var limits = new JobLimits { Basic = new JobBasicLimits { LimitFlags = 0x2000 } };
                var buffer = Marshal.AllocHGlobal(Marshal.SizeOf(limits));
                try { Marshal.StructureToPtr(limits, buffer, false); Check(SetInformationJobObject(job, 9, buffer, (uint)Marshal.SizeOf(limits))); }
                finally { Marshal.FreeHGlobal(buffer); }
                Check(AssignProcessToJobObject(job, process));
                Task.Run((Action)PumpOutput); Task.Run((Action)PumpInput);
                Check(ResumeThread(created.Thread) != uint.MaxValue);
                var observed = process;
                Task.Run(() => { WaitForSingleObject(observed, uint.MaxValue); uint code; GetExitCodeProcess(observed, out code); if (disposed == 0) Exited?.Invoke(unchecked((int)code)); });
            }
            catch (EntryPointNotFoundException) { Dispose(); throw new InvalidOperationException("内嵌终端需要Windows 10 1809或更新版本的ConPTY支持。"); }
            catch { if (created.Process != IntPtr.Zero) TerminateProcess(created.Process, 1); Dispose(); throw; }
            finally {
                Close(ref readInput); Close(ref writeInput); Close(ref readOutput); Close(ref writeOutput); Close(ref created.Thread);
                if (attributes != IntPtr.Zero) { DeleteProcThreadAttributeList(attributes); Marshal.FreeHGlobal(attributes); }
                if (environment != IntPtr.Zero) Marshal.FreeHGlobal(environment);
            }
        }
        internal void Write(string text)
        {
            if (disposed != 0 || text == null) return;
            try { if (!writes.TryAdd(Encoding.UTF8.GetBytes(text), 50)) throw new IOException("终端输入队列已满，请稍后重试。"); }
            catch (InvalidOperationException) when (disposed != 0) { }
        }
        internal void Resize(int columns, int rows)
        {
            if (disposed != 0 || console == IntPtr.Zero) return;
            var result = ResizePseudoConsole(console, new Coord(Math.Max(10, Math.Min(500, columns)), Math.Max(3, Math.Min(500, rows))));
            if (result < 0 && Running) Marshal.ThrowExceptionForHR(result);
        }
        private void PumpOutput()
        {
            var bytes = new byte[8192]; var chars = new char[Encoding.UTF8.GetMaxCharCount(8192)]; var decoder = Encoding.UTF8.GetDecoder();
            try { for (;;) { var count = output.Read(bytes, 0, bytes.Length); if (count == 0) break; var length = decoder.GetChars(bytes, 0, count, chars, 0); if (length > 0) Output?.Invoke(new string(chars, 0, length)); } }
            catch (Exception error) when (error is IOException || error is ObjectDisposedException) { }
        }
        private void PumpInput()
        {
            try { foreach (var bytes in writes.GetConsumingEnumerable()) { input.Write(bytes, 0, bytes.Length); input.Flush(); } }
            catch (Exception error) when (error is IOException || error is ObjectDisposedException) { }
        }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            writes.CompleteAdding(); Close(ref job); // Kills only this terminal's process tree.
            var handle = console; console = IntPtr.Zero;
            Task.Run(() => { if (handle != IntPtr.Zero) ClosePseudoConsole(handle); input?.Dispose(); output?.Dispose(); });
            Close(ref process);
        }
        private static void Check(bool value) { if (!value) throw new Win32Exception(Marshal.GetLastWin32Error()); }
        private static void Close(ref IntPtr handle) { if (handle != IntPtr.Zero) CloseHandle(handle); handle = IntPtr.Zero; }
        [StructLayout(LayoutKind.Sequential)] private struct Coord { public short X, Y; internal Coord(int x, int y) { X = (short)x; Y = (short)y; } }
        [StructLayout(LayoutKind.Sequential)] private struct StartupInfo { public int cb; public IntPtr reserved, desktop, title; public int x, y, xSize, ySize, xChars, yChars, fill, flags; public short show, reservedBytes; public IntPtr reserved2, stdIn, stdOut, stdErr; }
        [StructLayout(LayoutKind.Sequential)] private struct StartupInfoEx { public StartupInfo Startup; public IntPtr Attributes; }
        [StructLayout(LayoutKind.Sequential)] private struct ProcessInfo { public IntPtr Process, Thread; public uint ProcessId, ThreadId; }
        [StructLayout(LayoutKind.Sequential)] private struct JobBasicLimits { public long ProcessTime, JobTime; public uint LimitFlags; public UIntPtr Min, Max; public uint Active; public UIntPtr Affinity; public uint Priority, Scheduling; }
        [StructLayout(LayoutKind.Sequential)] private struct IoCounters { public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes; }
        [StructLayout(LayoutKind.Sequential)] private struct JobLimits { public JobBasicLimits Basic; public IoCounters Io; public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory; }
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CreatePipe(out IntPtr read, out IntPtr write, IntPtr attributes, int size);
        [DllImport("kernel32.dll")] private static extern int CreatePseudoConsole(Coord size, IntPtr input, IntPtr output, uint flags, out IntPtr console);
        [DllImport("kernel32.dll")] private static extern int ResizePseudoConsole(IntPtr console, Coord size);
        [DllImport("kernel32.dll")] private static extern void ClosePseudoConsole(IntPtr console);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previous, IntPtr returned);
        [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(IntPtr list);
        [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool CreateProcess(string application, StringBuilder command, IntPtr processAttributes, IntPtr threadAttributes, bool inherit, uint flags, IntPtr environment, string directory, ref StartupInfoEx startup, out ProcessInfo process);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern uint ResumeThread(IntPtr thread);
        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
        [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(IntPtr handle, out uint code);
        [DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr process, uint code);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, int type, IntPtr info, uint size);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    }
}
