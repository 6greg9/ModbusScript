using System.Diagnostics;
using System.IO.Ports;
using System.Net.Sockets;
using ModScript.Language;
using ModScript.Language.Ast;
using ModScript.Runtime.Transport;

namespace ModScript.Runtime;

public sealed record InterpreterOptions
{
    /// <summary>finally 的時間上限（SPEC 6.4，預設 5 秒）。</summary>
    public TimeSpan FinallyTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>事件佇列容量（滿了丟最舊的 Frame*/LineWaiting）。</summary>
    public int EventCapacity { get; init; } = 10_000;

    /// <summary>迴圈迭代之間的最小間隔（SPEC 6.5，1ms）。</summary>
    public TimeSpan MinLoopIteration { get; init; } = TimeSpan.FromMilliseconds(1);
}

public sealed record ScriptResult(FinishStatus Status, Diagnostic? Error, FinallyResult? Finally);

/// <summary>
/// 走訪 AST 執行 script（SPEC 第 8 節）。一個 Interpreter 只執行一次。
/// 事件由 <see cref="Events"/> 讀取。
/// </summary>
public sealed class Interpreter
{
    /// <summary>
    /// 陳述句結束後的流程。Retry 由 catch 內的 retry 產生，一路往外傳到所屬的 try（D-044）；
    /// Continue 往外傳到最內層的迴圈，進入下一次迭代（D-050）。
    /// Return 往外傳到副程式的呼叫，值放在 _returnValue（D-051）。
    /// </summary>
    private enum Flow { Normal, Break, Continue, Retry, Return }

    /// <summary>一條開著的連線。端點相同的裝置共用同一條（D-049）。</summary>
    private sealed class Link(string key, ConnectOptions options, IModbusTransport transport)
    {
        public string Key { get; } = key;
        public ConnectOptions Options { get; } = options;
        public IModbusTransport Transport { get; } = transport;
        /// <summary>綁在這條連線上的裝置數；降到 0 時關閉。</summary>
        public int Devices { get; set; }
        /// <summary>已關閉（MS3103 或沒有裝置使用）。綁在上面的裝置之後的讀寫都是 MS3104。</summary>
        public bool Closed { get; set; }
    }

    /// <summary>一台裝置：綁定的連線與 unit。預設裝置的 unit 由 unit 陳述句控制（_defaultUnit）。</summary>
    private sealed class DeviceState(Link link, byte unit)
    {
        public Link Link { get; } = link;
        public byte Unit { get; } = unit;
    }

    private sealed class Scope(Scope? parent)
    {
        private readonly Dictionary<string, Value> _vars = new();
        public Scope? Parent { get; } = parent;

        public bool TryGet(string name, out Value v)
        {
            for (var s = this; s is not null; s = s.Parent)
                if (s._vars.TryGetValue(name, out v!)) return true;
            v = null!;
            return false;
        }

        /// <summary>已存在於外層則重新指定，否則在目前範圍宣告。</summary>
        public void Set(string name, Value v)
        {
            for (var s = this; s is not null; s = s.Parent)
            {
                if (s._vars.ContainsKey(name)) { s._vars[name] = v; return; }
            }
            _vars[name] = v;
        }

        public void Declare(string name, Value v) => _vars[name] = v;
    }

    private readonly record struct ReadKey(string Device, byte Unit, AddressSpace Space, ushort Start, ushort Count, DataType Type);

    /// <summary>一次陳述句求值的內容：用於封包標記的位置與讀取快取。</summary>
    private sealed class EvalContext(SourceSpan span, Dictionary<ReadKey, object>? cache = null)
    {
        public SourceSpan Span { get; } = span;
        public Dictionary<ReadKey, object> Cache { get; } = cache ?? new();
    }

    private readonly ScriptNode _script;
    private readonly ITransportFactory _factory;
    private readonly ExecutionControl _control;
    private readonly InterpreterOptions _options;
    private readonly SubTable _subs;
    /// <summary>目前這一層（主程式或副程式本體）的迴圈圈數，由外到內。呼叫副程式時換成新的一份（D-051）。</summary>
    private List<int> _iterations = new();
    /// <summary>呼叫路徑，由外到內（D-051）。</summary>
    private readonly List<CallFrame> _callStack = new();
    /// <summary>目前副程式的裝置參數 → 呼叫時傳入的裝置名稱（D-051）。主程式為空。</summary>
    private Dictionary<string, string> _deviceAlias = new();
    private Value? _returnValue;
    /// <summary>全域常數（D-055）：主程式開始前依原始碼順序算好；變數查不到時再查這裡。</summary>
    private readonly Scope _consts = new(null);
    /// <summary>從 script 開始的單調時鐘；`elapsed` 用它（D-052）。</summary>
    private readonly Stopwatch _clock = new();
    private int _started;

    /// <summary>裝置名稱 → 綁定；預設裝置的鍵為 ""（D-049）。</summary>
    private readonly Dictionary<string, DeviceState> _devices = new();
    /// <summary>開著的連線。</summary>
    private readonly List<Link> _links = new();
    private byte _defaultUnit = 1;
    private string? _frameDevice;
    private ByteOrder _byteOrder = ByteOrder.ABCD;
    private bool _asciiLowFirst;   // option ascii_order = BA（D-047）
    private bool _oneBased;
    private bool _forceFc16;
    private TimeSpan _waitEvery = TimeSpan.FromMilliseconds(100);
    private SourceSpan _frameSpan;
    private DateTimeOffset _lastTx;

    public Interpreter(ScriptNode script, ITransportFactory factory, ExecutionControl? control = null, InterpreterOptions? options = null)
    {
        _script = script;
        _factory = factory;
        _control = control ?? new ExecutionControl();
        _options = options ?? new InterpreterOptions();
        _subs = SubTable.Build(script);
        Events = new ExecEventQueue(_options.EventCapacity);
        _control.Emit = Emit;
    }

    public ExecEventQueue Events { get; }
    public ExecutionControl Control => _control;

    private void Emit(ExecEvent e) => Events.Write(e);
    private static DateTimeOffset Now => DateTimeOffset.Now;

    // ───────────────────────── 進入點 ─────────────────────────

    public async Task<ScriptResult> RunAsync()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1)
            throw new InvalidOperationException("Interpreter 只能執行一次");

        _clock.Start();
        Emit(new ScriptStarted(Now));

        FinishStatus status;
        Diagnostic? error = null;
        using var mainCts = CancellationTokenSource.CreateLinkedTokenSource(_control.StopToken);
        var root = new Scope(null);
        try
        {
            await InitConsts(mainCts.Token).ConfigureAwait(false);
            await ExecStatements(_script.Body, root, mainCts.Token).ConfigureAwait(false);
            status = FinishStatus.Completed;
        }
        catch (ScriptFailureException f)
        {
            status = FinishStatus.Failed;
            error = f.Diagnostic;
        }
        catch (OperationCanceledException) when (_control.IsStopRequested)
        {
            status = FinishStatus.Stopped;
        }
        catch (Exception ex)
        {
            status = FinishStatus.Failed;
            error = new Diagnostic(Severity.Error, RuntimeCodes.Internal, $"內部錯誤：{ex.Message}", _frameSpan);
        }

        // 取消原本的執行（含進行中的 delay / wait），再以新的 token 執行 finally
        mainCts.Cancel();

        FinallyResult? fin = null;
        if (_script.Finally is { } finallyBlock)
            fin = await RunFinally(finallyBlock, root).ConfigureAwait(false);

        foreach (var link in _links.ToList())
            await CloseLink(link).ConfigureAwait(false);   // 關閉時的錯誤不影響結果

        Emit(new ScriptFinished(Now, status, error, fin));
        Events.Complete();
        return new ScriptResult(status, error, fin);
    }

    private async Task<FinallyResult> RunFinally(FinallyBlock block, Scope root)
    {
        _control.EnterFinally();
        var sw = Stopwatch.StartNew();
        using var cts = new CancellationTokenSource(_options.FinallyTimeout);
        try
        {
            await ExecBlock(block.Body, root, cts.Token).ConfigureAwait(false);
            return new FinallyResult(FinallyStatus.Completed, null, sw.Elapsed);
        }
        catch (ScriptFailureException f)
        {
            return new FinallyResult(FinallyStatus.Failed, f.Diagnostic, sw.Elapsed);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return new FinallyResult(FinallyStatus.TimedOut,
                new Diagnostic(Severity.Error, RuntimeCodes.FinallyTimeout,
                    $"finally 超過時間上限 {ValueFormatter.FormatDuration(_options.FinallyTimeout)}，已中止", _frameSpan),
                sw.Elapsed);
        }
        catch (Exception ex)
        {
            return new FinallyResult(FinallyStatus.Failed,
                new Diagnostic(Severity.Error, RuntimeCodes.Internal, $"內部錯誤：{ex.Message}", _frameSpan), sw.Elapsed);
        }
    }

    /// <summary>
    /// 算出最上層 const 的值（D-055）。值是常數運算式（Analyzer 檢查），不會讀寫裝置；
    /// 宣告本身不是執行的一行，沒有行事件、也不會停在斷點。
    /// </summary>
    private async ValueTask InitConsts(CancellationToken ct)
    {
        foreach (var c in _script.Body.OfType<ConstDecl>())
        {
            _frameSpan = c.Span;
            _consts.Declare(c.Name, await Eval(c.Value, _consts, new EvalContext(c.Span), ct).ConfigureAwait(false));
        }
    }

    // ───────────────────────── 陳述句 ─────────────────────────

    private async ValueTask<Flow> ExecBlock(Block block, Scope parent, CancellationToken ct) =>
        await ExecStatements(block.Statements, new Scope(parent), ct).ConfigureAwait(false);

    private async ValueTask<Flow> ExecStatements(IReadOnlyList<Stmt> stmts, Scope scope, CancellationToken ct)
    {
        foreach (var s in stmts)
        {
            if (s is SubDecl or ConstDecl) continue;   // 宣告本身不執行（D-051、D-055）
            var flow = await ExecStmt(s, scope, ct).ConfigureAwait(false);
            if (flow != Flow.Normal) return flow;
        }
        return Flow.Normal;
    }

    private async ValueTask<Flow> ExecStmt(Stmt s, Scope scope, CancellationToken ct)
    {
        var callStack = _callStack.Count == 0 ? null : _callStack.ToArray();
        await _control.BeforeStatementAsync(s.Span, callStack, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        Emit(new LineEntered(Now, s.Span, _iterations.ToArray(), callStack));
        _frameSpan = s.Span;
        try
        {
            var flow = await ExecCore(s, scope, ct).ConfigureAwait(false);
            Emit(new LineExited(Now, s.Span, LineResult.Ok));
            return flow;
        }
        catch (ScriptFailureException f)
        {
            // 錯誤發生在副程式內：補上呼叫路徑（最內層的陳述句先攔到，那時的路徑最完整）
            if (callStack is not null && f.Diagnostic.CallStack.Count == 0)
                f.Diagnostic = f.Diagnostic with { CallStack = callStack };
            // MS3103 之後連線已不能用，立即關閉；共用這條連線的裝置在重新 connect 前的讀寫一律 MS3104（D-044、D-049）
            if (f.Diagnostic.Code == RuntimeCodes.ConnectionError && f.Link is Link link) await CloseLink(link).ConfigureAwait(false);
            Emit(new LineExited(Now, s.Span, LineResult.Failed));
            throw;
        }
        catch (OperationCanceledException)
        {
            Emit(new LineExited(Now, s.Span, LineResult.Stopped));
            throw;
        }
        catch (Exception ex)
        {
            Emit(new LineExited(Now, s.Span, LineResult.Failed));
            throw ScriptFailureException.At(s.Span, RuntimeCodes.Internal, $"內部錯誤：{ex.Message}");
        }
    }

    private async ValueTask<Flow> ExecCore(Stmt s, Scope scope, CancellationToken ct)
    {
        switch (s)
        {
            case ConnectStmt c: await Connect(c, scope, ct); return Flow.Normal;
            case UnitStmt u:
            {
                var v = await Eval(u.Value, scope, new EvalContext(u.Span), ct);
                if (v is not IntValue { V: >= 1 and <= 247 } iv)
                    throw ScriptFailureException.At(u.Value.Span, RuntimeCodes.ValueOutOfRange, $"unit 必須是 1–247 的整數，這裡是 {v}");
                _defaultUnit = (byte)iv.V;   // 只影響預設裝置（D-049）
                return Flow.Normal;
            }
            case OptionStmt o: ApplyOption(o); return Flow.Normal;
            case WriteStmt w:
            {
                var ctx = new EvalContext(w.Span);
                var v = await Eval(w.Value, scope, ctx, ct);
                await Write(w.Target, v, scope, ctx, ct);
                return Flow.Normal;
            }
            case LetStmt { Value: CallExpr call } l:
            {
                var v = await Invoke(call, scope, new EvalContext(l.Span), ct)
                    ?? throw ScriptFailureException.At(call.Span, RuntimeCodes.MissingReturnValue, $"副程式 '{call.Name}' 沒有回傳值");
                scope.Set(l.Name, v);
                return Flow.Normal;
            }
            case LetStmt l:
                scope.Set(l.Name, await Eval(l.Value, scope, new EvalContext(l.Span), ct));
                return Flow.Normal;
            case CallStmt c:
                await Invoke(c.Call, scope, new EvalContext(c.Span), ct);   // 回傳值丟掉
                return Flow.Normal;
            case ReturnStmt r:
                _returnValue = r.Value is null ? null : await Eval(r.Value, scope, new EvalContext(r.Span), ct);
                return Flow.Return;
            case WaitStmt w: await Wait(w, scope, ct); return Flow.Normal;
            case DelayStmt d:
            {
                var t = await EvalDuration(d.Duration, scope, new EvalContext(d.Span), ct, "delay");
                await DelayAsync(t, ct);
                return Flow.Normal;
            }
            case ExpectStmt e:
            {
                var v = await Eval(e.Condition, scope, new EvalContext(e.Span), ct);
                if (!Operations.Truthy(v, e.Condition.Span))
                    await Fail(e.ElseFail, scope, e.Span, RuntimeCodes.ExpectFailed, "expect 條件不成立", ct);
                return Flow.Normal;
            }
            case FailStmt f:
                await Fail(f, scope, f.Span, RuntimeCodes.Fail, "fail", ct);
                return Flow.Normal;
            case LogStmt l:
            {
                var msg = await Interpolate(l.Message, scope, new EvalContext(l.Span), ct);
                Emit(new LogEmitted(Now, l.Span, msg));
                return Flow.Normal;
            }
            case IfStmt i:
            {
                var cache = new Dictionary<ReadKey, object>();
                foreach (var b in i.Branches)
                {
                    _frameSpan = b.Span;
                    var v = await Eval(b.Condition, scope, new EvalContext(b.Span, cache), ct);
                    if (Operations.Truthy(v, b.Condition.Span))
                        return await ExecBlock(b.Body, scope, ct);
                }
                return i.Else is { } e ? await ExecBlock(e, scope, ct) : Flow.Normal;
            }
            case RepeatStmt r: return await Repeat(r, scope, ct);
            case WhileStmt w: return await While(w, scope, ct);
            case LoopStmt l: return await Loop(l, scope, ct);
            case BreakStmt: return Flow.Break;
            case ContinueStmt: return Flow.Continue;
            case TryStmt t: return await Try(t, scope, ct);
            case RetryStmt: return Flow.Retry;
        }
        throw new InvalidOperationException($"未處理的陳述句 {s.GetType().Name}");
    }

    // ───────────── 副程式（D-051） ─────────────

    /// <summary>
    /// 呼叫副程式：引數在呼叫那一行求值一次（同一個讀取快取），本體在新的範圍執行，看不到呼叫端的變數。
    /// 回傳 return 的值；沒有帶值的 return 或沒有回傳值的副程式回傳 null。
    /// </summary>
    private async ValueTask<Value?> Invoke(CallExpr call, Scope scope, EvalContext ctx, CancellationToken ct)
    {
        if (_subs.Find(call.Name) is not { } sub || call.Args.Count != sub.Params.Count)
            throw ScriptFailureException.At(call.Span, RuntimeCodes.Internal, $"無法呼叫副程式 '{call.Name}'（靜態檢查應該已經擋下）");

        var frame = new Scope(null);
        var alias = new Dictionary<string, string>();
        for (int i = 0; i < sub.Params.Count; i++)
        {
            var name = sub.Params[i].Name;
            if (_subs.IsDeviceParam(sub, i))
            {
                if (call.Args[i] is not VarExpr v)
                    throw ScriptFailureException.At(call.Args[i].Span, RuntimeCodes.Internal, $"參數 {name} 必須傳入裝置名稱");
                alias[name] = _deviceAlias.GetValueOrDefault(v.Name, v.Name);
            }
            else frame.Declare(name, await Eval(call.Args[i], scope, ctx, ct));
        }

        var (savedAlias, savedIterations) = (_deviceAlias, _iterations);
        (_deviceAlias, _iterations) = (alias, new List<int>());
        _callStack.Add(new CallFrame(sub.Name, ctx.Span));
        Flow flow;
        Value? result;
        try
        {
            flow = await ExecBlock(sub.Body, frame, ct).ConfigureAwait(false);
            result = _returnValue;
            _returnValue = null;
        }
        finally
        {
            _callStack.RemoveAt(_callStack.Count - 1);
            (_deviceAlias, _iterations) = (savedAlias, savedIterations);
            _frameSpan = ctx.Span;
        }

        if (flow != Flow.Return) result = null;
        if (result is null && SubTable.ReturnsValue(sub))
            throw ScriptFailureException.At(call.Span, RuntimeCodes.MissingReturnValue,
                $"副程式 '{sub.Name}' 執行到結尾都沒有 return 值");
        return result;
    }

    /// <summary>位址實際所屬的裝置：副程式的裝置參數換成呼叫時傳入的裝置（D-051）。</summary>
    private string? DeviceOf(RegRef r) =>
        r.Device is { } d && _deviceAlias.TryGetValue(d, out var real) ? real : r.Device;

    private async ValueTask Fail(FailStmt? f, Scope scope, SourceSpan span, string code, string defaultMessage, CancellationToken ct)
    {
        var msg = f?.Message is { } m ? await Interpolate(m, scope, new EvalContext(span), ct) : defaultMessage;
        throw ScriptFailureException.At(span, code, msg);
    }

    // ───────────── connect / option ─────────────

    /// <summary>
    /// connect（D-018、D-049）：先解除這個名稱原本的綁定（沒有其他裝置使用那條連線時就關閉），
    /// 再找同一端點已開啟的連線共用（設定必須一致，不送封包）；沒有就開新的。
    /// 所以對同一個名稱再 connect 一次一定會重連。失敗時這個裝置維持未連線。
    /// </summary>
    private async ValueTask Connect(ConnectStmt c, Scope scope, CancellationToken ct)
    {
        var key = c.Device ?? "";
        var target = await Interpolate(c.Target, scope, new EvalContext(c.Span), ct);
        var opts = new ConnectOptions { Kind = c.Transport == TransportKind.Tcp ? ConnectionKind.Tcp : ConnectionKind.Rtu };
        if (c.Transport == TransportKind.Tcp)
        {
            if (!Analyzer.TryParseTcpTarget(target, out var host, out var port))
            {
                await Unbind(key).ConfigureAwait(false);
                throw new ScriptFailureException(new Diagnostic(Severity.Error, RuntimeCodes.ConnectionError,
                    $"無效的 TCP 位址 \"{target}\"", c.Target.Span)) { Device = c.Device };
            }
            opts = opts with { Target = host, Port = port };
        }
        else opts = opts with { Target = target };

        foreach (var o in c.Options)
        {
            var v = o.Literal is null ? null : await Eval(o.Literal, scope, new EvalContext(c.Span), ct);
            opts = (o.Key, v, o.Name) switch
            {
                ("unit", IntValue { V: >= 1 and <= 247 } u, _) => opts with { Unit = (byte)u.V },
                ("timeout", DurationValue { V.Ticks: > 0 } d, _) => opts with { Timeout = d.V },
                ("baud", IntValue { V: > 0 and <= int.MaxValue } b, _) => opts with { BaudRate = (int)b.V },
                ("parity", _, "N") => opts with { Parity = Parity.None },
                ("parity", _, "E") => opts with { Parity = Parity.Even },
                ("parity", _, "O") => opts with { Parity = Parity.Odd },
                ("stopbits", IntValue { V: 1 }, _) => opts with { StopBits = StopBits.One },
                ("stopbits", IntValue { V: 2 }, _) => opts with { StopBits = StopBits.Two },
                _ => throw ScriptFailureException.At(o.Span, RuntimeCodes.ValueOutOfRange, $"connect 選項 {o.Key} 的值無效"),
            };
        }

        await Unbind(key).ConfigureAwait(false);

        var endpoint = opts.EndpointKey;
        var link = _links.FirstOrDefault(l => !l.Closed && l.Key == endpoint);
        if (link is not null)
        {
            if (!link.Options.SameLinkSettings(opts))
                throw new ScriptFailureException(new Diagnostic(Severity.Error, RuntimeCodes.LinkSettingsMismatch,
                    $"\"{target}\" 和已開啟的連線共用同一個端點，設定必須相同（{link.Options.LinkSettingsText}，這裡是 {opts.LinkSettingsText}）；只有 unit 可以不同",
                    c.Span)) { Device = c.Device };
        }
        else
        {
            var transport = _factory.Create(opts);
            transport.Frame += OnFrame;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(opts.Timeout + TimeSpan.FromSeconds(opts.Kind == ConnectionKind.Tcp ? 0 : 1));
                try
                {
                    await transport.ConnectAsync(opts, timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new TimeoutException($"連線逾時（{ValueFormatter.FormatDuration(opts.Timeout)}）");
                }
            }
            catch (OperationCanceledException) { transport.Frame -= OnFrame; await SafeDispose(transport); throw; }
            catch (Exception ex)
            {
                transport.Frame -= OnFrame;
                await SafeDispose(transport);
                throw new ScriptFailureException(new Diagnostic(Severity.Error, RuntimeCodes.ConnectionError,
                    $"無法連線到 {opts}{DeviceSuffix(c.Device)}：{ex.Message}", c.Span)) { Device = c.Device };
            }
            link = new Link(endpoint, opts, transport);
            _links.Add(link);
        }

        link.Devices++;
        _devices[key] = new DeviceState(link, opts.Unit);
        if (c.Device is null) _defaultUnit = opts.Unit;
        (_factory as IDeviceBindingListener)?.DeviceBound(c.Device, opts);
    }

    private static string DeviceSuffix(string? device) => device is null ? "" : $"（裝置 {device}）";

    private static async ValueTask SafeDispose(IModbusTransport t)
    {
        try { await t.DisposeAsync(); } catch { }
    }

    /// <summary>解除裝置的綁定；沒有其他裝置使用那條連線時關閉它。</summary>
    private async ValueTask Unbind(string key)
    {
        if (!_devices.Remove(key, out var d) || d.Link.Closed) return;
        if (--d.Link.Devices <= 0) await CloseLink(d.Link).ConfigureAwait(false);
    }

    /// <summary>關閉連線。綁在上面的裝置保留綁定，之後的讀寫是 MS3104，直到各自重新 connect。</summary>
    private async ValueTask CloseLink(Link link)
    {
        if (link.Closed) return;
        link.Closed = true;
        _links.Remove(link);
        link.Transport.Frame -= OnFrame;
        await SafeDispose(link.Transport).ConfigureAwait(false);
    }

    /// <summary>位址目前送往的 unit（預設裝置依 unit 陳述句；未連線時為 0，Io 會先以 MS3104 失敗）。</summary>
    private byte UnitOf(string? device) =>
        device is null ? _defaultUnit : _devices.TryGetValue(device, out var d) ? d.Unit : (byte)0;

    private void ApplyOption(OptionStmt o)
    {
        switch (o.Key)
        {
            case "byteorder" when Enum.TryParse<ByteOrder>(o.Name, out var bo): _byteOrder = bo; break;
            case "ascii_order" when o.Name is "AB" or "BA": _asciiLowFirst = o.Name == "BA"; break;
            case "addressing" when o.Name is "zero_based" or "one_based": _oneBased = o.Name == "one_based"; break;
            case "write_mode" when o.Name is "auto" or "fc16": _forceFc16 = o.Name == "fc16"; break;
            case "wait_every" when o.Literal is DurationLiteral d: _waitEvery = d.Value; break;
            default:
                throw ScriptFailureException.At(o.Span, RuntimeCodes.ValueOutOfRange, $"無效的 option {o.Key}");
        }
    }

    // ───────────── wait / delay ─────────────

    /// <summary>`elapsed`：從 script 開始經過的時間，捨去到整數毫秒；暫停的時間也算（D-052）。</summary>
    private TimeSpan Elapsed => TimeSpan.FromTicks(_clock.Elapsed.Ticks / TimeSpan.TicksPerMillisecond * TimeSpan.TicksPerMillisecond);

    private async ValueTask Wait(WaitStmt w, Scope scope, CancellationToken ct)
    {
        TimeSpan? holdFor = w.HoldFor is null ? null : await EvalDuration(w.HoldFor, scope, new EvalContext(w.Span), ct, "for");
        var every = w.Every is null ? _waitEvery : await EvalDuration(w.Every, scope, new EvalContext(w.Span), ct, "every");
        TimeSpan? timeout = w.Timeout is null ? null : await EvalDuration(w.Timeout, scope, new EvalContext(w.Span), ct, "timeout");
        if (every <= TimeSpan.Zero) every = TimeSpan.FromMilliseconds(1);

        var sw = Stopwatch.StartNew();
        int poll = 0;
        TimeSpan? trueSince = null;           // for：這一段連續成立從何時開始（sw 的時間）
        var longestHeld = TimeSpan.Zero;
        while (true)
        {
            poll++;
            // 輪詢的時間點取讀取「之前」，和逾時同一個起點（第一次輪詢就是 0）：
            // 取讀取之後的話，第一次讀取較慢時 for T timeout T 會差一點點而逾時
            var polledAt = poll == 1 ? TimeSpan.Zero : sw.Elapsed;
            _frameSpan = w.Span;
            var ctx = new EvalContext(w.Span);   // 每次輪詢都是新的一次求值
            Value shown, result;
            if (w.Condition is BinaryExpr { Op: var op } cmp && op.IsComparison())
            {
                var left = await Eval(cmp.Left, scope, ctx, ct);
                var right = await Eval(cmp.Right, scope, ctx, ct);
                result = Operations.Binary(op, left, right, cmp.Span);
                shown = left;
            }
            else
            {
                result = shown = await Eval(w.Condition, scope, ctx, ct);
            }
            var ok = Operations.Truthy(result, w.Condition.Span);
            if (holdFor is not { } need || need <= TimeSpan.Zero)
            {
                Emit(new LineWaiting(Now, w.Span, poll, ValueFormatter.Format(shown)));
                if (ok) return;
            }
            else
            {
                // 持續成立（D-052）：只看輪詢的時間點；一次不成立就重新計時
                if (ok) trueSince ??= polledAt;
                else trueSince = null;
                var held = trueSince is { } since ? polledAt - since : TimeSpan.Zero;
                if (held > longestHeld) longestHeld = held;
                Emit(new LineWaiting(Now, w.Span, poll, ValueFormatter.Format(shown), held, need));
                if (ok && held >= need) return;
            }

            var wait = every;
            if (trueSince is not null && holdFor is { } h && h - (sw.Elapsed - trueSince.Value) is var toGo && toGo < wait)
                wait = toGo;                  // 到期時再輪詢一次（和逾時的處理相同，D-016）
            if (timeout is { } t)
            {
                var remaining = t - sw.Elapsed;
                if (remaining <= TimeSpan.Zero)
                {
                    var held = holdFor is { } hf && hf > TimeSpan.Zero
                        ? $"，最長連續成立 {ValueFormatter.FormatMeasured(longestHeld)} / {ValueFormatter.FormatDuration(hf)}"
                        : "";
                    await Fail(w.ElseFail, scope, w.Span, RuntimeCodes.WaitTimeout,
                        $"wait 逾時（{ValueFormatter.FormatDuration(t)}，輪詢 {poll} 次，最後值 {ValueFormatter.Format(shown)}{held}）", ct);
                }
                if (remaining < wait) wait = remaining;
            }
            await DelayAsync(wait, ct);
        }
    }

    private async ValueTask<TimeSpan> EvalDuration(Expr e, Scope scope, EvalContext ctx, CancellationToken ct, string what)
    {
        var v = await Eval(e, scope, ctx, ct);
        if (v is not DurationValue d)
            throw ScriptFailureException.At(e.Span, RuntimeCodes.TypeError, $"{what} 必須是時間，這裡是{v.TypeName} {v}");
        if (d.V < TimeSpan.Zero)
            throw ScriptFailureException.At(e.Span, RuntimeCodes.ValueOutOfRange, $"{what} 不可為負值（{d}）");
        return d.V;
    }

    /// <summary>
    /// 至少等待 <paramref name="t"/>（以 Stopwatch 量測，見 D-016）。
    /// Task.Delay(TimeSpan) 會把毫秒無條件捨去（0.7ms 變成 Delay(0) 立刻完成），
    /// 而且依系統 tick 計時，可能比要求的時間早約 1ms 完成；不足的部分以無條件進位的毫秒補等。
    /// </summary>
    private static async Task DelayAsync(TimeSpan t, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (t <= TimeSpan.Zero) return;
        const double maxMs = int.MaxValue - 1;
        var start = Stopwatch.GetTimestamp();
        while (true)
        {
            var remaining = t - Stopwatch.GetElapsedTime(start);
            if (remaining <= TimeSpan.Zero) return;
            var ms = Math.Min(Math.Ceiling(remaining.TotalMilliseconds), maxMs);
            await Task.Delay(TimeSpan.FromMilliseconds(ms), ct).ConfigureAwait(false);
        }
    }

    // ───────────── 迴圈 ─────────────

    private async ValueTask IterationGuard(long startTicks, CancellationToken ct)
    {
        // 每次迭代之間至少間隔 MinLoopIteration；Windows 的 Task.Delay(1) 實際約 15ms，所以用 Yield 補足
        var min = _options.MinLoopIteration;
        while (Stopwatch.GetElapsedTime(startTicks) < min)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Yield();
        }
    }

    private async ValueTask<Flow> Repeat(RepeatStmt r, Scope scope, CancellationToken ct)
    {
        var v = await Eval(r.Count, scope, new EvalContext(r.Span), ct);
        if (v is not IntValue { V: >= 0 } n)
            throw ScriptFailureException.At(r.Count.Span, RuntimeCodes.ValueOutOfRange, $"repeat 次數必須是非負整數，這裡是 {v}");

        var loopScope = new Scope(scope);
        _iterations.Add(0);
        try
        {
            for (long i = 0; i < n.V; i++)
            {
                var start = Stopwatch.GetTimestamp();
                _iterations[^1] = (int)Math.Min(i, int.MaxValue);
                if (r.IndexName is { } name) loopScope.Declare(name, new IntValue(i));
                var flow = await ExecBlock(r.Body, loopScope, ct);
                if (flow == Flow.Break) break;
                if (flow is Flow.Retry or Flow.Return) return flow;
                await IterationGuard(start, ct);
            }
        }
        finally { _iterations.RemoveAt(_iterations.Count - 1); }
        return Flow.Normal;
    }

    private async ValueTask<Flow> While(WhileStmt w, Scope scope, CancellationToken ct)
    {
        TimeSpan? timeout = w.Timeout is null ? null : await EvalDuration(w.Timeout, scope, new EvalContext(w.Span), ct, "timeout");
        var sw = Stopwatch.StartNew();
        _iterations.Add(0);
        try
        {
            for (int i = 0; ; i++)
            {
                var start = Stopwatch.GetTimestamp();
                if (timeout is { } t && sw.Elapsed > t)
                    throw ScriptFailureException.At(w.Span, RuntimeCodes.WhileTimeout, $"while 超過 timeout {ValueFormatter.FormatDuration(t)}");
                _frameSpan = w.Span;
                var c = await Eval(w.Condition, scope, new EvalContext(w.Span), ct);
                if (!Operations.Truthy(c, w.Condition.Span)) break;
                _iterations[^1] = i;
                var flow = await ExecBlock(w.Body, scope, ct);
                if (flow == Flow.Break) break;
                if (flow is Flow.Retry or Flow.Return) return flow;
                await IterationGuard(start, ct);
            }
        }
        finally { _iterations.RemoveAt(_iterations.Count - 1); }
        return Flow.Normal;
    }

    private async ValueTask<Flow> Loop(LoopStmt l, Scope scope, CancellationToken ct)
    {
        _iterations.Add(0);
        try
        {
            for (int i = 0; ; i = i == int.MaxValue ? i : i + 1)
            {
                var start = Stopwatch.GetTimestamp();
                _iterations[^1] = i;
                var flow = await ExecBlock(l.Body, scope, ct);
                if (flow == Flow.Break) break;
                if (flow is Flow.Retry or Flow.Return) return flow;
                await IterationGuard(start, ct);
            }
        }
        finally { _iterations.RemoveAt(_iterations.Count - 1); }
        return Flow.Normal;
    }

    // ───────────── try / catch / retry（D-044） ─────────────

    private async ValueTask<Flow> Try(TryStmt t, Scope scope, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            var start = Stopwatch.GetTimestamp();
            ScriptFailureException caught;
            CatchClause clause;
            ErrorKind kind;
            try
            {
                // try 區塊內的 Break 與「回到外層 try」的 Retry 都直接往外傳
                return await ExecBlock(t.Body, scope, ct).ConfigureAwait(false);
            }
            catch (ScriptFailureException f) when (Match(t, f.Diagnostic) is { } m)
            {
                (caught, clause, kind) = (f, m.Clause, m.Kind);
            }

            Emit(new ErrorCaught(Now, clause.Span, kind, caught.Diagnostic));

            var catchScope = new Scope(scope);
            var d = caught.Diagnostic;
            catchScope.Declare("error_kind", new StringValue(kind.Keyword()));
            catchScope.Declare("error_code", new StringValue(d.Code));
            catchScope.Declare("error_message", new StringValue(d.Message));
            catchScope.Declare("error_line", new IntValue(d.Span.StartLine));
            catchScope.Declare("error_device", new StringValue(caught.Device ?? ""));   // D-049

            // catch 內的錯誤往外傳，不會被同一個 try 的其他 catch 攔截
            var flow = await ExecBlock(clause.Body, catchScope, ct).ConfigureAwait(false);
            if (flow != Flow.Retry) return flow;

            Emit(new TryRetried(Now, t.Span, attempt));
            await IterationGuard(start, ct);
        }
    }

    private static (CatchClause Clause, ErrorKind Kind)? Match(TryStmt t, Diagnostic d)
    {
        if (RuntimeCodes.KindOf(d.Code) is not { } kind) return null;
        foreach (var c in t.Catches)
            if (c.CatchesAll || c.Kinds.Any(k => k.Kind == kind)) return (c, kind);
        return null;
    }

    // ───────────────────────── 運算式 ─────────────────────────

    private async ValueTask<Value> Eval(Expr e, Scope scope, EvalContext ctx, CancellationToken ct)
    {
        switch (e)
        {
            case IntLiteral i: return new IntValue(i.Value);
            case FloatLiteral f: return new FloatValue(f.Value);
            case BoolLiteral b: return BoolValue.Of(b.Value);
            case DurationLiteral d: return new DurationValue(d.Value);
            case ElapsedExpr: return new DurationValue(Elapsed);
            case StringLiteral s: return new StringValue(await Interpolate(s, scope, ctx, ct));
            case VarExpr v:
                return scope.TryGet(v.Name, out var val) || _consts.TryGet(v.Name, out val)
                    ? val
                    : throw ScriptFailureException.At(v.Span, RuntimeCodes.UndefinedVariable, $"變數 '{v.Name}' 尚未宣告");
            case ArrayExpr a:
            {
                var items = new Value[a.Items.Count];
                for (int i = 0; i < items.Length; i++) items[i] = await Eval(a.Items[i], scope, ctx, ct);
                return new ArrayValue(items);
            }
            case UnaryExpr u:
                return Operations.Unary(u.Op, await Eval(u.Operand, scope, ctx, ct), u.Span);
            case BinaryExpr { Op: BinaryOp.And } and:
            {
                var l = await Eval(and.Left, scope, ctx, ct);
                if (!Operations.Truthy(l, and.Left.Span)) return BoolValue.False;
                return BoolValue.Of(Operations.Truthy(await Eval(and.Right, scope, ctx, ct), and.Right.Span));
            }
            case BinaryExpr { Op: BinaryOp.Or } or:
            {
                var l = await Eval(or.Left, scope, ctx, ct);
                if (Operations.Truthy(l, or.Left.Span)) return BoolValue.True;
                return BoolValue.Of(Operations.Truthy(await Eval(or.Right, scope, ctx, ct), or.Right.Span));
            }
            case BinaryExpr b:
            {
                var l = await Eval(b.Left, scope, ctx, ct);
                var r = await Eval(b.Right, scope, ctx, ct);
                return Operations.Binary(b.Op, l, r, b.Span);
            }
            case RegRef r: return await Read(r, scope, ctx, ct);
            case CallExpr c:
                throw ScriptFailureException.At(c.Span, RuntimeCodes.Internal, "呼叫副程式只能單獨一行或寫在 let 的右邊（靜態檢查應該已經擋下）");
        }
        throw new InvalidOperationException($"未處理的運算式 {e.GetType().Name}");
    }

    private async ValueTask<string> Interpolate(StringLiteral s, Scope scope, EvalContext ctx, CancellationToken ct)
    {
        if (s.PlainText is { } plain) return plain;
        var sb = new System.Text.StringBuilder();
        foreach (var p in s.Parts)
        {
            switch (p)
            {
                case TextPart t: sb.Append(t.Text); break;
                case ExprPart x: sb.Append(ValueFormatter.Format(await Eval(x.Expr, scope, ctx, ct))); break;
            }
        }
        return sb.ToString();
    }

    // ───────────── 位址解析 ─────────────

    private readonly record struct Address(ushort Start, ushort Count, int Elements);

    private async ValueTask<long> EvalIndex(Expr e, Scope scope, EvalContext ctx, CancellationToken ct)
    {
        var v = await Eval(e, scope, ctx, ct);
        if (v is not IntValue i)
            throw ScriptFailureException.At(e.Span, RuntimeCodes.TypeError, $"位址必須是整數，這裡是{v.TypeName} {v}");
        var addr = _oneBased ? i.V - 1 : i.V;
        if (addr is < 0 or > 65535)
            throw ScriptFailureException.At(e.Span, RuntimeCodes.AddressError,
                $"位址 {i.V} 超出範圍（{(_oneBased ? "1–65536" : "0–65535")}）");
        return addr;
    }

    private async ValueTask<Address> Resolve(RegRef r, Scope scope, EvalContext ctx, CancellationToken ct, bool isWrite)
    {
        var start = await EvalIndex(r.Index, scope, ctx, ct);
        int regsPerElem = r.Space.IsBitSpace() || r.Bit is not null ? 1 : r.EffectiveType.RegisterCount();
        long count;
        if (r.RangeEnd is { } endExpr)
        {
            var end = await EvalIndex(endExpr, scope, ctx, ct);
            if (end < start)
                throw ScriptFailureException.At(r.Span, RuntimeCodes.AddressError, $"範圍起點大於終點（{start}..{end}）");
            count = end - start + 1;
            if (count % regsPerElem != 0)
                throw ScriptFailureException.At(r.Span, RuntimeCodes.AddressError,
                    $"範圍長度 {count} 不是 {r.EffectiveType.Keyword()} 的整數倍");
        }
        else count = regsPerElem;

        if (start + count - 1 > 65535)
            throw ScriptFailureException.At(r.Span, RuntimeCodes.AddressError, "位址範圍超出 65535");
        int limit = (r.Space.IsBitSpace(), isWrite) switch
        {
            (true, false) => Analyzer.MaxReadBits,
            (true, true) => Analyzer.MaxWriteCoils,
            (false, false) => Analyzer.MaxReadRegisters,
            (false, true) => Analyzer.MaxWriteRegisters,
        };
        if (count > limit)
            throw ScriptFailureException.At(r.Span, RuntimeCodes.AddressError, $"一次存取 {count} 個，超過協定上限 {limit}");
        return new Address((ushort)start, (ushort)count, (int)(count / regsPerElem));
    }

    // ───────────── 讀取 ─────────────

    private async ValueTask<Value> Read(RegRef r, Scope scope, EvalContext ctx, CancellationToken ct)
    {
        var a = await Resolve(r, scope, ctx, ct, isWrite: false);
        var device = DeviceOf(r);
        var key = new ReadKey(device ?? "", UnitOf(device), r.Space, a.Start, a.Count, r.EffectiveType);
        if (!ctx.Cache.TryGetValue(key, out var raw))
        {
            raw = r.Space switch
            {
                AddressSpace.Coil => await Io(r, ctx, ModbusFunctionCodes.ReadCoils, (t, u, c) => t.ReadCoilsAsync(u, a.Start, a.Count, c), ct),
                AddressSpace.DiscreteInput => await Io(r, ctx, ModbusFunctionCodes.ReadDiscreteInputs, (t, u, c) => t.ReadDiscreteInputsAsync(u, a.Start, a.Count, c), ct),
                AddressSpace.HoldingRegister => await Io(r, ctx, ModbusFunctionCodes.ReadHoldingRegisters, (t, u, c) => t.ReadHoldingRegistersAsync(u, a.Start, a.Count, c), ct),
                _ => (object)await Io(r, ctx, ModbusFunctionCodes.ReadInputRegisters, (t, u, c) => t.ReadInputRegistersAsync(u, a.Start, a.Count, c), ct),
            };
            ctx.Cache[key] = raw;
        }

        if (raw is bool[] bits)
        {
            if (bits.Length < a.Count) throw ShortResponse(r);
            return r.IsRange ? new ArrayValue(bits.Take(a.Count).Select(b => (Value)BoolValue.Of(b)).ToArray()) : BoolValue.Of(bits[0]);
        }

        var regs = (ushort[])raw;
        if (regs.Length < a.Count) throw ShortResponse(r);
        if (r.Bit is { } bit) return new IntValue((regs[0] >> bit) & 1);
        var type = r.EffectiveType;
        if (type == DataType.Ascii) return new StringValue(RegisterCodec.DecodeAscii(regs.AsSpan(0, a.Count), _asciiLowFirst));
        if (!r.IsRange) return RegisterCodec.Decode(regs, type, _byteOrder);
        var n = type.RegisterCount();
        var items = new Value[a.Elements];
        for (int i = 0; i < items.Length; i++)
            items[i] = RegisterCodec.Decode(regs.AsSpan(i * n, n), type, _byteOrder);
        return new ArrayValue(items);
    }

    private ScriptFailureException ShortResponse(RegRef r) =>
        new(new Diagnostic(Severity.Error, RuntimeCodes.ConnectionError, $"回應的資料長度不足{DeviceSuffix(DeviceOf(r))}", r.Span))
        {
            Device = DeviceOf(r),
            Link = _devices.TryGetValue(DeviceOf(r) ?? "", out var d) ? d.Link : null,
        };

    // ───────────── 寫入 ─────────────

    private async ValueTask Write(RegRef r, Value v, Scope scope, EvalContext ctx, CancellationToken ct)
    {
        if (r.Space.IsReadOnly())
            throw ScriptFailureException.At(r.Span, RuntimeCodes.ReadOnlySpace, $"{r.Space.Keyword()} 是唯讀空間");
        var a = await Resolve(r, scope, ctx, ct, isWrite: true);

        if (r.Space == AddressSpace.Coil)
        {
            if (!r.IsRange)
            {
                var b = Operations.ToBit(v, r.Span);
                await Io(r, ctx, ModbusFunctionCodes.WriteSingleCoil, async (t, u, c) => { await t.WriteSingleCoilAsync(u, a.Start, b, c); return 0; }, ct);
                return;
            }
            var arr = RequireArray(v, a.Elements, r);
            var bits = arr.Items.Select(x => Operations.ToBit(x, r.Span)).ToArray();
            await Io(r, ctx, ModbusFunctionCodes.WriteMultipleCoils, async (t, u, c) => { await t.WriteMultipleCoilsAsync(u, a.Start, bits, c); return 0; }, ct);
            return;
        }

        // 保持暫存器
        if (r.Bit is { } bit)
        {
            // read-modify-write：FC03 讀 → 改 bit → FC06 寫（fc16 模式用 FC16）
            var on = Operations.ToBit(v, r.Span);
            var cur = await Io(r, ctx, ModbusFunctionCodes.ReadHoldingRegisters, (t, u, c) => t.ReadHoldingRegistersAsync(u, a.Start, 1, c), ct);
            if (cur.Length < 1) throw ShortResponse(r);
            var nv = on ? (ushort)(cur[0] | (1 << bit)) : (ushort)(cur[0] & ~(1 << bit));
            await WriteRegisters(r, a.Start, [nv], ctx, ct);
            return;
        }

        var type = r.EffectiveType;
        ushort[] regs;
        if (type == DataType.Ascii)
        {
            if (v is not StringValue s)
                throw ScriptFailureException.At(r.Span, RuntimeCodes.TypeError, $"ascii 只能寫入字串，這裡是{v.TypeName} {v}");
            try { regs = RegisterCodec.EncodeAscii(s.V, a.Count, _asciiLowFirst); }
            catch (ArgumentOutOfRangeException ex)
            {
                throw ScriptFailureException.At(r.Span, RuntimeCodes.ValueOutOfRange, FirstLine(ex.Message));
            }
        }
        else if (r.IsRange)
        {
            var arr = RequireArray(v, a.Elements, r);
            regs = arr.Items.SelectMany(x => EncodeChecked(x, type, r)).ToArray();
        }
        else regs = EncodeChecked(v, type, r);
        await WriteRegisters(r, a.Start, regs, ctx, ct);
    }

    private async ValueTask WriteRegisters(RegRef r, ushort start, ushort[] regs, EvalContext ctx, CancellationToken ct)
    {
        if (regs.Length == 1 && !_forceFc16)
            await Io(r, ctx, ModbusFunctionCodes.WriteSingleRegister, async (t, u, c) => { await t.WriteSingleRegisterAsync(u, start, regs[0], c); return 0; }, ct);
        else
            await Io(r, ctx, ModbusFunctionCodes.WriteMultipleRegisters, async (t, u, c) => { await t.WriteMultipleRegistersAsync(u, start, regs, c); return 0; }, ct);
    }

    private ushort[] EncodeChecked(Value v, DataType type, RegRef r)
    {
        try { return RegisterCodec.Encode(v, type, _byteOrder); }
        catch (ArgumentOutOfRangeException ex)
        {
            throw ScriptFailureException.At(r.Span, RuntimeCodes.ValueOutOfRange, FirstLine(ex.Message));
        }
        catch (ArgumentException ex)
        {
            throw ScriptFailureException.At(r.Span, RuntimeCodes.TypeError, ex.Message);
        }
    }

    private static string FirstLine(string s) => s.Split('\n', 2)[0].Split(" (Parameter", 2)[0].Trim();

    private static ArrayValue RequireArray(Value v, int length, RegRef r)
    {
        if (v is not ArrayValue arr)
            throw ScriptFailureException.At(r.Span, RuntimeCodes.TypeError, $"範圍寫入需要長度 {length} 的陣列，這裡是{v.TypeName} {v}");
        if (arr.Items.Count != length)
            throw ScriptFailureException.At(r.Span, RuntimeCodes.ValueOutOfRange, $"範圍需要 {length} 個值，陣列有 {arr.Items.Count} 個");
        return arr;
    }

    // ───────────── Modbus 呼叫 ─────────────

    /// <summary>對 <paramref name="r"/> 所屬的裝置送出一筆交易。op 的參數為 (transport, unit, token)。</summary>
    private async ValueTask<T> Io<T>(RegRef r, EvalContext ctx, byte fc,
        Func<IModbusTransport, byte, CancellationToken, Task<T>> op, CancellationToken ct)
    {
        var span = r.Span;
        var device = DeviceOf(r);
        if (!_devices.TryGetValue(device ?? "", out var d) || d.Link.Closed)
            throw new ScriptFailureException(new Diagnostic(Severity.Error, RuntimeCodes.NotConnected,
                device is null ? "尚未連線（請先執行 connect）" : $"裝置 {device} 尚未連線（請先執行 connect … as {device}）", span))
            { Device = device };

        var link = d.Link;
        var unit = device is null ? _defaultUnit : d.Unit;
        var suffix = DeviceSuffix(device);
        _frameSpan = ctx.Span;
        _frameDevice = device;
        try
        {
            return await op(link.Transport, unit, ct).ConfigureAwait(false);
        }
        catch (ModbusProtocolException ex)
        {
            throw new ScriptFailureException(new ModbusDiagnostic(Severity.Error, RuntimeCodes.ModbusException,
                $"Modbus 例外回應{suffix}：FC{ex.FunctionCode:D2} exception {ex.ExceptionCode:D2} ({ModbusFunctionCodes.ExceptionName(ex.ExceptionCode)})",
                span, ex.FunctionCode, ex.ExceptionCode)) { Device = device };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (TimeoutException)
        {
            throw new ScriptFailureException(new ModbusDiagnostic(Severity.Error, RuntimeCodes.ModbusTimeout,
                $"Modbus 逾時{suffix}：FC{fc:D2} 沒有回應", span, fc, null)) { Device = device };
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
        {
            throw new ScriptFailureException(new ModbusDiagnostic(Severity.Error, RuntimeCodes.ConnectionError,
                $"連線錯誤{suffix}：FC{fc:D2} {ex.Message}", span, fc, null)) { Device = device, Link = link };
        }
    }

    private void OnFrame(FrameDirection dir, byte[] bytes)
    {
        var now = Now;
        if (dir == FrameDirection.Tx)
        {
            _lastTx = now;
            Emit(new FrameSent(now, _frameSpan, bytes, _frameDevice));
        }
        else
        {
            Emit(new FrameReceived(now, _frameSpan, bytes, now - _lastTx, _frameDevice));
        }
    }
}
