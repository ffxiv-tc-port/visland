namespace visland.Helpers;

/// <summary>同一航點上「應該前進卻原地重試」的持續時間看門狗（上坐騎、互動）。純邏輯、不碰遊戲、不配置；只在 framework 執行緒用。</summary>
/// <remarks>契約：<see cref="Observe"/> 只在那個重試分支真的走到的幀呼叫。兩次呼叫間隔超過 <see cref="GapMs"/>＝中間有別的事
/// （施放、視窗、暫停、等待、副本、讓位），從頭計時 ⇒ 使用者設的等待與暫停不會被算進去。逾時只回報一次，直到重新計時或 <see cref="Reset"/>。</remarks>
public sealed class RouteWaitWatch
{
    public const long GapMs = 2000;

    private readonly long _limitMs;
    private long _since = -1;
    private long _last;
    private bool _fired;

    public RouteWaitWatch(long limitMs) => _limitMs = limitMs;

    public long LimitMs => _limitMs;

    /// <returns>true＝這一次剛好超過上限（只回一次）。</returns>
    public bool Observe(long now)
    {
        if (_since < 0 || now - _last > GapMs)
        {
            _since = now;
            _fired = false;
        }
        _last = now;
        if (_fired || now - _since < _limitMs)
            return false;
        _fired = true;
        return true;
    }

    public void Reset()
    {
        _since = -1;
        _fired = false;
    }
}
