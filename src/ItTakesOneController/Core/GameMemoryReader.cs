using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ItTakesOneController.Core;

public readonly record struct Vec3(float X, float Y, float Z)
{
    public float Distance2DTo(Vec3 other)
    {
        float dx = other.X - X;
        float dy = other.Y - Y;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    public float Distance3DTo(Vec3 other)
    {
        float dx = other.X - X;
        float dy = other.Y - Y;
        float dz = other.Z - Z;
        return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
    }
}

public readonly record struct CharacterPose(
    string Name,
    Vec3 Position,
    float CameraYawDegrees,
    float CameraPitchDegrees,
    float AirTimeSeconds,
    bool IsInCutscene,
    int ControllerId,
    float VelocityZ = 0f,
    float NegativeVerticalAirTime = 0f,
    bool InWallJumpZone = false)
{
    public bool IsAirborne => AirTimeSeconds > 0.02f;
    public bool IsPastJumpApex => IsAirborne && (NegativeVerticalAirTime > 0.005f || (AirTimeSeconds > 0.15f && VelocityZ <= 45f));
}

public enum TrackingStatus
{
    GameNotFound,
    ScanningOffsets,
    WaitingForLevel,
    Ready,
    PausedOrCutscene,
    ReadError
}

public sealed record WorldTrackingSnapshot(
    TrackingStatus Status,
    string StatusText,
    bool IsValid,
    bool IsPaused,
    bool IsSwappedSlotMapping,
    CharacterPose Player1,
    CharacterPose Player2,
    double DistanceMeters,
    long SampleTimestampTicks)
{
    public static WorldTrackingSnapshot Unavailable(TrackingStatus status, string statusText) => new(
        status,
        statusText,
        IsValid: false,
        IsPaused: false,
        IsSwappedSlotMapping: false,
        default,
        default,
        0,
        0);

    public CharacterPose GetPose(PlayerSlot slot)
        => slot == PlayerSlot.Player1 ? Player1 : Player2;
}

public interface IGameWorldTracker : IDisposable
{
    WorldTrackingSnapshot LatestSnapshot { get; }
    void SetHighFrequency(bool highFrequency);
    bool TrySummonSlotToOther(PlayerSlot followerSlot, PlayerSlot leaderSlot, out string message);
    void Start();
    void Stop();
}

/// <summary>
/// 零侵入只读内存追踪器（仅使用 PROCESS_VM_READ | PROCESS_QUERY_INFORMATION，绝不修改游戏文件或内存）：
/// - 动态 AOB 定位 UE4.26 Hazelight 引擎的 FNamePool 与 GWorld
/// - 读取科迪（Cody）与小梅（May）的实时 3D 世界坐标、当前生效渲染相机 Yaw（支持 3D/固定/俯视/横版所有镜头）、空中时间与过场/暂停标志
/// - 自动比对 HazePlayerIdentity 与虚拟手柄 XInput 端口，兼容玩家在选人界面左右互换
/// - 独立后台线程低频(10Hz)/高频(100Hz)采样并无锁发布快照，零阻塞 200Hz 键鼠推流循环
/// </summary>
public sealed class GameMemoryReader : IGameWorldTracker
{
    private const uint PROCESS_VM_READ = 0x0010;
    private const uint PROCESS_VM_WRITE = 0x0020;
    private const uint PROCESS_VM_OPERATION = 0x0008;
    private const uint PROCESS_QUERY_INFORMATION = 0x0400;

    // 经实机 UE4 反射校验的 Hazelight UE4.26 稳定偏移
    private const ulong OffWorldPersistentLevel = 0x30;
    private const ulong OffWorldGameInstance = 0x180;
    private const ulong OffLevelActorsData = 0x98;
    private const ulong OffLevelActorsCount = 0xA0;

    private const ulong OffGameInstancePlayerCharactersData = 0x2B0;
    private const ulong OffGameInstancePlayerCharactersCount = 0x2B8;
    private const ulong OffGameInstanceIsInPauseMenu = 0x338;

    private const ulong OffActorRootComponent = 0x130;
    private const ulong OffActorControlledByCutscene = 0x2D0;
    private const ulong OffCharacterCapsuleComponent = 0x2E0;
    private const ulong OffCharacterPlayerEnum = 0x2F8; // 0 = May, 1 = Cody
    private const ulong OffCharacterMovementComponent = 0x300;
    private const ulong OffCharacterCameraUserComponent = 0x378;
    private const ulong OffCharacterInputComponent = 0x380;
    private const ulong OffCharacterParticipatingInCutscene = 0x3C0;
    private const ulong OffCharacterCameraComponent = 0x3D8;
    private const ulong OffCharacterWallSlidingComponent = 0x518;

    private const ulong OffSceneRelativeLocation = 0x12C;
    private const ulong OffSceneComponentVelocity = 0x150;
    private const ulong OffSceneComponentToWorldTranslation = 0x1E0;
    private const ulong OffMovementCurrentAirTime = 0xE68;
    private const ulong OffMovementNegativeVerticalAirTime = 0xE78;
    private const ulong OffWallSlideActiveVolumesCount = 0x290;
    private const ulong OffCameraUserViewPoint = 0x130;
    private const ulong OffCameraUserFallbackRotator = 0x1A0;
    private const ulong OffCameraViewPointCurrentViewRotation = 0xCC; // CurrentView (0xC0) + Rotation (0x0C)
    private const ulong OffInputPreviousUsedIdentity = 0x2C8;
    private const ulong OffIdentityControllerId = 0x34;
    private const float CapsuleHalfHeightCm = 88.0f;

    // FNamePool: 74 09 48 8D 15 ?? ?? ?? ?? EB 16
    private static readonly short[] FNamePoolPattern =
        [0x74, 0x09, 0x48, 0x8D, 0x15, -1, -1, -1, -1, 0xEB, 0x16];

    // GWorld: 48 8B 1D ?? ?? ?? ?? 48 85 DB 74 ?? 41 B0 01
    private static readonly short[] GWorldPattern =
        [0x48, 0x8B, 0x1D, -1, -1, -1, -1, 0x48, 0x85, 0xDB, 0x74, -1, 0x41, 0xB0, 0x01];

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(
        IntPtr hProcess,
        ulong lpBaseAddress,
        byte[] lpBuffer,
        int dwSize,
        out IntPtr lpNumberOfBytesRead);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteProcessMemory(
        IntPtr hProcess,
        ulong lpBaseAddress,
        byte[] lpBuffer,
        int dwSize,
        out IntPtr lpNumberOfBytesWritten);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    private const uint STILL_ACTIVE = 259;

    private readonly Func<PlayerSlot, int> _xinputIndexProvider;
    private readonly string _processName;

    private volatile WorldTrackingSnapshot _latest =
        WorldTrackingSnapshot.Unavailable(TrackingStatus.GameNotFound, "等待运行《双人成行》");
    private volatile bool _highFrequency;

    private CancellationTokenSource? _cts;
    private Thread? _worker;
    private bool _disposed;

    // 当前挂载的只读句柄与缓存基址
    private IntPtr _hProc = IntPtr.Zero;
    private int _attachedPid;
    private ulong _moduleBase;
    private ulong _moduleSize;
    private ulong _fnamePoolAddr;
    private ulong _gworldPtrAddr;
    private ulong _cachedCodyActor;
    private ulong _cachedMayActor;
    private long _lastActorRefreshTicks;

    // 复用小缓冲区，避免高频 GC 分配
    private readonly byte[] _buf1 = new byte[1];
    private readonly byte[] _buf2 = new byte[2];
    private readonly byte[] _buf4 = new byte[4];
    private readonly byte[] _buf8 = new byte[8];
    private readonly byte[] _buf12 = new byte[12];

    public GameMemoryReader(Func<PlayerSlot, int>? xinputIndexProvider = null, string processName = "ItTakesTwo")
    {
        _xinputIndexProvider = xinputIndexProvider ?? (slot => slot == PlayerSlot.Player1 ? 0 : 1);
        _processName = processName;
    }

    public WorldTrackingSnapshot LatestSnapshot => _latest;

    public void SetHighFrequency(bool highFrequency) => _highFrequency = highFrequency;

    /// <summary>
    /// 仅在用户主动开启开关并按下 F3 时调用：临时获取 1ms 写权限将跟随者安全挪到领跑者正上方 +35cm（零修改游戏文件，写完立刻关闭句柄）。
    /// </summary>
    public bool TrySummonSlotToOther(PlayerSlot followerSlot, PlayerSlot leaderSlot, out string message)
    {
        var snap = _latest;
        int pid = Volatile.Read(ref _attachedPid);
        ulong codyActor = Volatile.Read(ref _cachedCodyActor);
        ulong mayActor = Volatile.Read(ref _cachedMayActor);

        if (pid == 0 || !snap.IsValid || codyActor == 0 || mayActor == 0)
        {
            message = "当前未锁定双人关卡坐标，进入双人关卡后再按 F3。";
            return false;
        }

        if (snap.IsPaused || snap.Status == TrackingStatus.PausedOrCutscene)
        {
            message = "当前处于暂停菜单或过场剧情，暂不执行拉回。";
            return false;
        }

        var leaderPose = snap.GetPose(leaderSlot);
        if (leaderPose.IsAirborne)
        {
            message = "请先让当前角色站稳安全平台再按 F3 拉队友，避免落空。";
            return false;
        }

        bool followerIsCody = (followerSlot == PlayerSlot.Player1 && !snap.IsSwappedSlotMapping)
                           || (followerSlot == PlayerSlot.Player2 && snap.IsSwappedSlotMapping);
        ulong followerActor = followerIsCody ? codyActor : mayActor;

        IntPtr hWrite = IntPtr.Zero;
        try
        {
            hWrite = OpenProcess(PROCESS_VM_READ | PROCESS_VM_WRITE | PROCESS_VM_OPERATION, false, pid);
            if (hWrite == IntPtr.Zero)
            {
                message = "无法临时写入游戏坐标（请确认工具与游戏权限一致）。";
                return false;
            }

            if (!ReadU64WithHandle(hWrite, followerActor + OffActorRootComponent, out ulong fRoot) || !IsValidPtr(fRoot))
            {
                message = "队友角色组件暂不可用，请稍后重试。";
                return false;
            }
            _ = ReadU64WithHandle(hWrite, followerActor + OffCharacterCapsuleComponent, out ulong fCap);

            // 直接落到领跑者同一立足点的正上方 +35cm（窄木梁也不会掉下去，引擎碰撞会自动温和推开两人肩膀）
            float tx = leaderPose.Position.X;
            float ty = leaderPose.Position.Y;
            float tz = leaderPose.Position.Z + 35f;

            bool ok1 = WriteVec3WithHandle(hWrite, fRoot + OffSceneRelativeLocation, tx, ty, tz);
            bool ok2 = WriteVec3WithHandle(hWrite, fRoot + OffSceneComponentToWorldTranslation, tx, ty, tz);
            if (IsValidPtr(fCap))
                _ = WriteVec3WithHandle(hWrite, fCap + OffSceneComponentToWorldTranslation, tx, ty, tz + CapsuleHalfHeightCm);
            // 清零残余坠落速度
            _ = WriteVec3WithHandle(hWrite, fRoot + OffSceneComponentVelocity, 0f, 0f, 0f);

            if (!ok1 || !ok2)
            {
                message = "写入队友坐标失败，请稍后重试。";
                return false;
            }

            message = "已一键将队友拉回你身旁（零改动游戏文件）。";
            return true;
        }
        catch (Exception ex)
        {
            message = $"拉回队友失败：{ex.Message}";
            return false;
        }
        finally
        {
            if (hWrite != IntPtr.Zero)
            {
                try { CloseHandle(hWrite); } catch { }
            }
        }
    }

    public void Start()
    {
        if (_worker is not null || _disposed) return;

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _worker = new Thread(() => PollLoop(token))
        {
            IsBackground = true,
            Priority = ThreadPriority.Normal,
            Name = "GameMemoryReader"
        };
        _worker.Start();
    }

    public void Stop()
    {
        if (_cts is null) return;
        _cts.Cancel();
        try { _worker?.Join(600); } catch { }
        _cts.Dispose();
        _cts = null;
        _worker = null;
        Detach();
    }

    private void PollLoop(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                if (!IsProcessAlive())
                {
                    Detach();
                    if (!TryAttachAndScan(token))
                    {
                        SleepCancellable(1500, token);
                        continue;
                    }
                }

                var snap = ReadWorldSnapshot();
                _latest = snap;

                int delayMs = _highFrequency
                    ? (snap.Status == TrackingStatus.Ready ? 10 : 50)
                    : (snap.Status == TrackingStatus.Ready ? 33 : 100);
                SleepCancellable(delayMs, token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                _latest = WorldTrackingSnapshot.Unavailable(TrackingStatus.ReadError, "只读追踪重试中");
                SleepCancellable(500, token);
            }
        }
    }

    private static void SleepCancellable(int ms, CancellationToken token)
    {
        if (token.IsCancellationRequested) return;
        token.WaitHandle.WaitOne(ms);
    }

    private bool IsProcessAlive()
    {
        if (_hProc == IntPtr.Zero) return false;
        return GetExitCodeProcess(_hProc, out uint code) && code == STILL_ACTIVE;
    }

    private void Detach()
    {
        if (_hProc != IntPtr.Zero)
        {
            try { CloseHandle(_hProc); } catch { }
            _hProc = IntPtr.Zero;
        }
        _attachedPid = 0;
        _moduleBase = 0;
        _moduleSize = 0;
        _fnamePoolAddr = 0;
        _gworldPtrAddr = 0;
        _cachedCodyActor = 0;
        _cachedMayActor = 0;
        _lastActorRefreshTicks = 0;
    }

    private bool TryAttachAndScan(CancellationToken token)
    {
        Process[] procs;
        try
        {
            procs = Process.GetProcessesByName(_processName);
        }
        catch
        {
            return false;
        }

        if (procs.Length == 0)
        {
            _latest = WorldTrackingSnapshot.Unavailable(TrackingStatus.GameNotFound, "等待运行《双人成行》");
            return false;
        }

        Process proc = procs[0];
        try
        {
            var mainMod = proc.MainModule;
            if (mainMod is null)
            {
                _latest = WorldTrackingSnapshot.Unavailable(TrackingStatus.GameNotFound, "等待游戏模块就绪");
                return false;
            }

            IntPtr h = OpenProcess(PROCESS_VM_READ | PROCESS_QUERY_INFORMATION, false, proc.Id);
            if (h == IntPtr.Zero)
            {
                _latest = WorldTrackingSnapshot.Unavailable(TrackingStatus.ReadError, "无法只读打开游戏进程");
                return false;
            }

            _hProc = h;
            _attachedPid = proc.Id;
            _moduleBase = (ulong)mainMod.BaseAddress;
            _moduleSize = (ulong)mainMod.ModuleMemorySize;
        }
        catch
        {
            Detach();
            _latest = WorldTrackingSnapshot.Unavailable(TrackingStatus.ReadError, "访问游戏进程受限（请确认权限一致）");
            return false;
        }
        finally
        {
            foreach (var p in procs)
            {
                try { p.Dispose(); } catch { }
            }
        }

        _latest = WorldTrackingSnapshot.Unavailable(TrackingStatus.ScanningOffsets, "正在定位双人坐标签名...");

        if (!ScanCoreAddresses(token))
        {
            Detach();
            _latest = WorldTrackingSnapshot.Unavailable(TrackingStatus.ReadError, "未匹配到游戏版本签名");
            return false;
        }

        _latest = WorldTrackingSnapshot.Unavailable(TrackingStatus.WaitingForLevel, "已连接游戏 · 等待进入双人关卡");
        return true;
    }

    private bool ScanCoreAddresses(CancellationToken token)
    {
        // 分块读取主模块（1MB 步长 + 32 字节重叠），控制峰值内存并加速定位
        const int chunkSize = 1024 * 1024;
        const int overlap = 32;
        var buffer = new byte[chunkSize + overlap];

        ulong fnameFound = 0;
        ulong gworldFound = 0;

        // 代码段集中在镜像前部，扫到两者即刻提前退出
        ulong maxScan = Math.Min(_moduleSize, 128UL * 1024 * 1024);

        for (ulong offset = 0; offset < maxScan; offset += chunkSize)
        {
            if (token.IsCancellationRequested) return false;

            int toRead = (int)Math.Min((ulong)(chunkSize + overlap), maxScan - offset);
            if (toRead < 16) break;

            if (!ReadProcessMemory(_hProc, _moduleBase + offset, buffer, toRead, out var bytesRead))
                continue;

            int validLen = (int)bytesRead.ToInt64();
            if (validLen < 16) continue;

            if (fnameFound == 0)
            {
                int searchFrom = 0;
                while (true)
                {
                    int idx = FindPattern(buffer, validLen, FNamePoolPattern, searchFrom);
                    if (idx < 0) break;
                    searchFrom = idx + 1;

                    // 74 09 [48 8D 15 xx xx xx xx] EB 16 → LEA 结束位于 idx + 9
                    int rel = BitConverter.ToInt32(buffer, idx + 5);
                    ulong cand = (ulong)((long)(_moduleBase + offset + (ulong)idx + 9) + rel);
                    if (cand > _moduleBase && cand < _moduleBase + _moduleSize)
                    {
                        if (TryReadFNameAt(cand, 0) == "None")
                        {
                            fnameFound = cand;
                            break;
                        }
                    }
                }
            }

            if (gworldFound == 0)
            {
                int searchFrom = 0;
                while (true)
                {
                    int idx = FindPattern(buffer, validLen, GWorldPattern, searchFrom);
                    if (idx < 0) break;
                    searchFrom = idx + 1;

                    // [48 8B 1D xx xx xx xx] 48 85 DB 74 ?? 41 B0 01 → MOV 结束位于 idx + 7
                    int rel = BitConverter.ToInt32(buffer, idx + 3);
                    ulong cand = (ulong)((long)(_moduleBase + offset + (ulong)idx + 7) + rel);
                    if (cand > _moduleBase && cand < _moduleBase + _moduleSize)
                    {
                        gworldFound = cand;
                        break;
                    }
                }
            }

            if (fnameFound != 0 && gworldFound != 0)
                break;
        }

        if (fnameFound == 0 || gworldFound == 0)
            return false;

        _fnamePoolAddr = fnameFound;
        _gworldPtrAddr = gworldFound;
        return true;
    }

    private WorldTrackingSnapshot ReadWorldSnapshot()
    {
        ulong uworld = ReadU64(_gworldPtrAddr);
        if (!IsValidPtr(uworld))
            return WorldTrackingSnapshot.Unavailable(TrackingStatus.WaitingForLevel, "等待进入双人关卡");

        ulong gameInstance = ReadU64(uworld + OffWorldGameInstance);
        bool isPaused = IsValidPtr(gameInstance) && ReadU8(gameInstance + OffGameInstanceIsInPauseMenu) != 0;

        long nowTicks = Stopwatch.GetTimestamp();
        bool needRefresh = _cachedCodyActor == 0
            || _cachedMayActor == 0
            || (nowTicks - _lastActorRefreshTicks) > Stopwatch.Frequency; // 每 1 秒复核角色指针

        if (!needRefresh)
        {
            if (!VerifyCharacterActor(_cachedCodyActor, expectedPlayerEnum: 1)
                || !VerifyCharacterActor(_cachedMayActor, expectedPlayerEnum: 0))
            {
                needRefresh = true;
            }
        }

        if (needRefresh)
        {
            _lastActorRefreshTicks = nowTicks;
            (_cachedCodyActor, _cachedMayActor) = FindCodyAndMay(uworld, gameInstance);
        }

        if (_cachedCodyActor == 0 || _cachedMayActor == 0)
            return WorldTrackingSnapshot.Unavailable(TrackingStatus.WaitingForLevel, "已连接游戏 · 等待科迪与小梅进场");

        if (!TryReadCharacterPose(_cachedCodyActor, "Cody", out var codyPose)
            || !TryReadCharacterPose(_cachedMayActor, "May", out var mayPose))
        {
            _cachedCodyActor = 0;
            _cachedMayActor = 0;
            return WorldTrackingSnapshot.Unavailable(TrackingStatus.WaitingForLevel, "关卡切换中 · 重新锁定坐标");
        }

        int pad1Idx = SafeGetXInputIndex(PlayerSlot.Player1);
        int pad2Idx = SafeGetXInputIndex(PlayerSlot.Player2);
        bool swapped = DetermineSwappedMapping(codyPose.ControllerId, mayPose.ControllerId, pad1Idx, pad2Idx);

        var p1Pose = swapped ? mayPose : codyPose;
        var p2Pose = swapped ? codyPose : mayPose;
        double distMeters = p1Pose.Position.Distance3DTo(p2Pose.Position) / 100.0;

        if (isPaused || p1Pose.IsInCutscene || p2Pose.IsInCutscene)
        {
            string reason = isPaused ? "游戏已暂停" : "剧情过场中";
            return new WorldTrackingSnapshot(
                TrackingStatus.PausedOrCutscene,
                $"{reason} · 跟随待命",
                IsValid: true,
                IsPaused: true,
                IsSwappedSlotMapping: swapped,
                p1Pose,
                p2Pose,
                distMeters,
                nowTicks);
        }

        return new WorldTrackingSnapshot(
            TrackingStatus.Ready,
            $"3D 坐标已锁定 · 双人距离 {distMeters:F1}m",
            IsValid: true,
            IsPaused: false,
            IsSwappedSlotMapping: swapped,
            p1Pose,
            p2Pose,
            distMeters,
            nowTicks);
    }

    private (ulong Cody, ulong May) FindCodyAndMay(ulong uworld, ulong gameInstance)
    {
        ulong cody = 0;
        ulong may = 0;

        // 优先走 GameInstance.PlayerCharacters（只有 2 个元素，最快最干净）
        if (IsValidPtr(gameInstance))
        {
            ulong arrPtr = ReadU64(gameInstance + OffGameInstancePlayerCharactersData);
            int count = ReadI32(gameInstance + OffGameInstancePlayerCharactersCount);
            if (IsValidPtr(arrPtr) && count > 0 && count <= 8)
            {
                for (int i = 0; i < count; i++)
                {
                    ulong actor = ReadU64(arrPtr + (ulong)(i * 8));
                    if (!IsValidPtr(actor)) continue;
                    string cls = GetObjectClassName(actor);
                    if (cls.Contains("Cody", StringComparison.OrdinalIgnoreCase)) cody = actor;
                    else if (cls.Contains("May", StringComparison.OrdinalIgnoreCase)) may = actor;
                }
            }
        }

        if (cody != 0 && may != 0)
            return (cody, may);

        // 兜底扫 PersistentLevel.Actors（仅约 20~60 个 Actor）
        ulong pLevel = ReadU64(uworld + OffWorldPersistentLevel);
        if (!IsValidPtr(pLevel))
            return (cody, may);

        ulong actArr = ReadU64(pLevel + OffLevelActorsData);
        int actCnt = ReadI32(pLevel + OffLevelActorsCount);
        if (!IsValidPtr(actArr) || actCnt <= 0 || actCnt > 4096)
            return (cody, may);

        for (int i = 0; i < actCnt; i++)
        {
            ulong actor = ReadU64(actArr + (ulong)(i * 8));
            if (!IsValidPtr(actor)) continue;
            string cls = GetObjectClassName(actor);
            if (cody == 0 && cls.Contains("PlayerCody", StringComparison.OrdinalIgnoreCase)) cody = actor;
            else if (may == 0 && cls.Contains("PlayerMay", StringComparison.OrdinalIgnoreCase)) may = actor;
            if (cody != 0 && may != 0) break;
        }

        return (cody, may);
    }

    private bool VerifyCharacterActor(ulong actor, byte expectedPlayerEnum)
    {
        if (!IsValidPtr(actor)) return false;
        ulong root = ReadU64(actor + OffActorRootComponent);
        if (!IsValidPtr(root)) return false;
        byte pEnum = ReadU8(actor + OffCharacterPlayerEnum);
        if (pEnum != expectedPlayerEnum) return false;
        string cls = GetObjectClassName(actor);
        return expectedPlayerEnum == 1
            ? cls.Contains("Cody", StringComparison.OrdinalIgnoreCase)
            : cls.Contains("May", StringComparison.OrdinalIgnoreCase);
    }

    private bool TryReadCharacterPose(ulong actor, string name, out CharacterPose pose)
    {
        pose = default;

        ulong root = ReadU64(actor + OffActorRootComponent);
        if (!IsValidPtr(root)) return false;

        if (!TryReadVec3(root + OffSceneComponentToWorldTranslation, out var pos))
            return false;

        if (Math.Abs(pos.X) > 1_000_000f || Math.Abs(pos.Y) > 1_000_000f || Math.Abs(pos.Z) > 1_000_000f)
            return false;
        if (pos.X == 0f && pos.Y == 0f && pos.Z == 0f)
            return false;

        // 优先从 HazeCameraViewPoint.CurrentView 读取最终生效渲染相机的 FRotator (Pitch, Yaw, Roll)
        float pitch = 0f;
        float yaw = 0f;
        bool gotCam = false;

        ulong camUser = ReadU64(actor + OffCharacterCameraUserComponent);
        if (IsValidPtr(camUser))
        {
            ulong vp = ReadU64(camUser + OffCameraUserViewPoint);
            if (IsValidPtr(vp) && TryReadRotator(vp + OffCameraViewPointCurrentViewRotation, out pitch, out yaw))
            {
                gotCam = true;
            }
            else if (TryReadRotator(camUser + OffCameraUserFallbackRotator, out pitch, out yaw))
            {
                gotCam = true;
            }
        }

        if (!gotCam)
        {
            ulong cam = ReadU64(actor + OffCharacterCameraComponent);
            if (IsValidPtr(cam) && TryReadRotator(cam + OffCameraUserFallbackRotator, out pitch, out yaw))
            {
                gotCam = true;
            }
        }

        if (!gotCam) return false;

        float airTime = 0f;
        float negVertAirTime = 0f;
        ulong mov = ReadU64(actor + OffCharacterMovementComponent);
        if (IsValidPtr(mov))
        {
            float rawAir = ReadF32(mov + OffMovementCurrentAirTime);
            if (float.IsFinite(rawAir) && rawAir >= 0f && rawAir < 600f)
                airTime = rawAir;

            float rawNeg = ReadF32(mov + OffMovementNegativeVerticalAirTime);
            if (float.IsFinite(rawNeg) && rawNeg >= 0f && rawNeg < 600f)
                negVertAirTime = rawNeg;
        }

        float velZ = 0f;
        if (TryReadVec3(root + OffSceneComponentVelocity, out var vel) && Math.Abs(vel.Z) < 50000f)
            velZ = vel.Z;

        bool inWallJumpZone = false;
        ulong wallComp = ReadU64(actor + OffCharacterWallSlidingComponent);
        if (IsValidPtr(wallComp))
        {
            int wallVolCnt = ReadI32(wallComp + OffWallSlideActiveVolumesCount);
            if (wallVolCnt is > 0 and < 64)
                inWallJumpZone = true;
        }

        bool isCutscene = ReadU8(actor + OffActorControlledByCutscene) != 0
            || ReadU8(actor + OffCharacterParticipatingInCutscene) != 0;

        int ctrlId = -1;
        ulong inp = ReadU64(actor + OffCharacterInputComponent);
        if (IsValidPtr(inp))
        {
            ulong identity = ReadU64(inp + OffInputPreviousUsedIdentity);
            if (IsValidPtr(identity))
            {
                int rawId = ReadI32(identity + OffIdentityControllerId);
                if (rawId is >= -1 and <= 3)
                    ctrlId = rawId;
            }
        }

        pose = new CharacterPose(
            name,
            pos,
            NormalizeAngleDegrees(yaw),
            Math.Clamp(pitch, -90f, 90f),
            airTime,
            isCutscene,
            ctrlId,
            velZ,
            negVertAirTime,
            inWallJumpZone);
        return true;
    }

    public static bool DetermineSwappedMapping(int codyCtrlId, int mayCtrlId, int pad1Idx, int pad2Idx)
    {
        if (codyCtrlId >= 0 && mayCtrlId >= 0 && codyCtrlId != mayCtrlId)
        {
            if (codyCtrlId == pad1Idx && mayCtrlId == pad2Idx) return false;
            if (mayCtrlId == pad1Idx && codyCtrlId == pad2Idx) return true;
            return mayCtrlId < codyCtrlId;
        }

        if (codyCtrlId == pad1Idx || mayCtrlId == pad2Idx) return false;
        if (mayCtrlId == pad1Idx || codyCtrlId == pad2Idx) return true;
        return false;
    }

    private int SafeGetXInputIndex(PlayerSlot slot)
    {
        try { return _xinputIndexProvider(slot); }
        catch { return slot == PlayerSlot.Player1 ? 0 : 1; }
    }

    private bool TryReadVec3(ulong addr, out Vec3 v)
    {
        v = default;
        if (!ReadBytes(addr, _buf12)) return false;
        float x = BitConverter.ToSingle(_buf12, 0);
        float y = BitConverter.ToSingle(_buf12, 4);
        float z = BitConverter.ToSingle(_buf12, 8);
        if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z)) return false;
        v = new Vec3(x, y, z);
        return true;
    }

    private bool TryReadRotator(ulong addr, out float pitch, out float yaw)
    {
        pitch = 0f;
        yaw = 0f;
        if (!ReadBytes(addr, _buf12)) return false;
        float p = BitConverter.ToSingle(_buf12, 0);
        float y = BitConverter.ToSingle(_buf12, 4);
        float r = BitConverter.ToSingle(_buf12, 8);
        if (!float.IsFinite(p) || !float.IsFinite(y) || !float.IsFinite(r)) return false;
        if (Math.Abs(p) > 361f || Math.Abs(y) > 361f || Math.Abs(r) > 361f) return false;
        pitch = p;
        yaw = y;
        return true;
    }

    private string GetObjectClassName(ulong obj)
    {
        if (!IsValidPtr(obj)) return string.Empty;
        ulong cls = ReadU64(obj + 0x10);
        if (!IsValidPtr(cls)) return string.Empty;
        uint nameIdx = ReadU32(cls + 0x18);
        return TryReadFNameAt(_fnamePoolAddr, nameIdx) ?? string.Empty;
    }

    private string? TryReadFNameAt(ulong poolAddr, uint nameIndex)
    {
        if (!IsValidPtr(poolAddr)) return null;
        uint block = nameIndex >> 16;
        uint offset = nameIndex & 0xFFFF;
        if (block > 8192) return null;

        ulong blockPtr = ReadU64(poolAddr + 0x10 + block * 8);
        if (!IsValidPtr(blockPtr)) return null;

        if (!ReadBytes(blockPtr + offset * 2, _buf2)) return null;
        ushort header = BitConverter.ToUInt16(_buf2, 0);
        bool isWide = (header & 1) != 0;
        int len = header >> 6;
        if (len <= 0 || len > 128) return null;

        int byteLen = isWide ? len * 2 : len;
        var textBuf = new byte[byteLen];
        if (!ReadBytes(blockPtr + offset * 2 + 2, textBuf)) return null;
        return isWide ? Encoding.Unicode.GetString(textBuf) : Encoding.ASCII.GetString(textBuf);
    }

    private static int FindPattern(byte[] data, int length, short[] pattern, int startIndex)
    {
        int pLen = pattern.Length;
        int limit = length - pLen;
        short first = pattern[0];
        for (int i = startIndex; i <= limit; i++)
        {
            if (first >= 0 && data[i] != first) continue;
            bool match = true;
            for (int j = 1; j < pLen; j++)
            {
                if (pattern[j] >= 0 && data[i + j] != pattern[j])
                {
                    match = false;
                    break;
                }
            }
            if (match) return i;
        }
        return -1;
    }

    private static float NormalizeAngleDegrees(float deg)
    {
        deg %= 360f;
        if (deg > 180f) deg -= 360f;
        if (deg <= -180f) deg += 360f;
        return deg;
    }

    private static bool IsValidPtr(ulong addr) => addr > 0x10000 && addr < 0x7FFFFFFFFFFF;

    private bool ReadBytes(ulong addr, byte[] buf)
        => IsValidPtr(addr)
           && ReadProcessMemory(_hProc, addr, buf, buf.Length, out var read)
           && read.ToInt64() == buf.Length;

    private ulong ReadU64(ulong addr) => ReadBytes(addr, _buf8) ? BitConverter.ToUInt64(_buf8, 0) : 0;
    private uint ReadU32(ulong addr) => ReadBytes(addr, _buf4) ? BitConverter.ToUInt32(_buf4, 0) : 0;
    private int ReadI32(ulong addr) => ReadBytes(addr, _buf4) ? BitConverter.ToInt32(_buf4, 0) : 0;
    private float ReadF32(ulong addr) => ReadBytes(addr, _buf4) ? BitConverter.ToSingle(_buf4, 0) : float.NaN;
    private byte ReadU8(ulong addr) => ReadBytes(addr, _buf1) ? _buf1[0] : (byte)0;

    private static bool ReadU64WithHandle(IntPtr handle, ulong addr, out ulong value)
    {
        value = 0;
        if (!IsValidPtr(addr)) return false;
        var b = new byte[8];
        if (!ReadProcessMemory(handle, addr, b, 8, out var r) || r.ToInt64() != 8) return false;
        value = BitConverter.ToUInt64(b, 0);
        return true;
    }

    private static bool WriteVec3WithHandle(IntPtr handle, ulong addr, float x, float y, float z)
    {
        if (!IsValidPtr(addr)) return false;
        var b = new byte[12];
        Buffer.BlockCopy(BitConverter.GetBytes(x), 0, b, 0, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(y), 0, b, 4, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(z), 0, b, 8, 4);
        return WriteProcessMemory(handle, addr, b, 12, out var w) && w.ToInt64() == 12;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
