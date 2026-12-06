using Dalamud.Plugin.Ipc;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace visland.IPC;

public class NavmeshIPC {
    public const string Name = "vnavmesh";

    private readonly ICallGateSubscriber<bool> _navIsReady;
    private readonly ICallGateSubscriber<float> _navBuildProgress;
    private readonly ICallGateSubscriber<bool> _navReload;
    private readonly ICallGateSubscriber<bool> _navRebuild;
    private readonly ICallGateSubscriber<object> _navPathfindCancelAll;
    private readonly ICallGateSubscriber<Vector3, Vector3, bool, Task<List<Vector3>>> _navPathfind;
    private readonly ICallGateSubscriber<Vector3, Vector3, bool, CancellationToken, Task<List<Vector3>>> _navPathfindCancelable;
    private readonly ICallGateSubscriber<bool> _navIsAutoLoad;
    private readonly ICallGateSubscriber<bool, object> _navSetAutoLoad;
    private readonly ICallGateSubscriber<Vector3, float, float, Vector3?> _queryMeshNearestPoint;
    private readonly ICallGateSubscriber<Vector3, bool, float, Vector3?> _queryMeshPointOnFloor;
    private readonly ICallGateSubscriber<List<Vector3>, bool, object> _pathMoveTo;
    private readonly ICallGateSubscriber<object> _pathStop;
    private readonly ICallGateSubscriber<bool> _pathIsRunning;
    private readonly ICallGateSubscriber<int> _pathNumWaypoints;
    private readonly ICallGateSubscriber<bool> _pathGetMovementAllowed;
    private readonly ICallGateSubscriber<bool, object> _pathSetMovementAllowed;
    private readonly ICallGateSubscriber<bool> _pathGetAlignCamera;
    private readonly ICallGateSubscriber<bool, object> _pathSetAlignCamera;
    private readonly ICallGateSubscriber<float> _pathGetTolerance;
    private readonly ICallGateSubscriber<float, object> _pathSetTolerance;
    private readonly ICallGateSubscriber<Vector3, bool, bool> _pathfindAndMoveTo;
    private readonly ICallGateSubscriber<bool> _pathfindInProgress;
    private readonly ICallGateSubscriber<List<Vector3>> _pathListWaypoints;
    private readonly ICallGateSubscriber<List<Vector3>, bool, string, object> _pathMoveToOwned;
    private readonly ICallGateSubscriber<string, bool> _pathStopIfOwner;
    private readonly ICallGateSubscriber<Vector3, bool, string, bool> _pathfindAndMoveToOwned;

    /// <summary>交給 vnavmesh 的移動一律帶這個擁有者，停的時候只停自己的。</summary>
    public const string Owner = "visland";

    public NavmeshIPC() {
        _navIsReady = Service.Interface.GetIpcSubscriber<bool>($"{Name}.Nav.IsReady");
        _navBuildProgress = Service.Interface.GetIpcSubscriber<float>($"{Name}.Nav.BuildProgress");
        _navReload = Service.Interface.GetIpcSubscriber<bool>($"{Name}.Nav.Reload");
        _navRebuild = Service.Interface.GetIpcSubscriber<bool>($"{Name}.Nav.Rebuild");
        _navPathfindCancelAll = Service.Interface.GetIpcSubscriber<object>($"{Name}.Nav.PathfindCancelAll");
        _navPathfind = Service.Interface.GetIpcSubscriber<Vector3, Vector3, bool, Task<List<Vector3>>>($"{Name}.Nav.Pathfind");
        _navPathfindCancelable = Service.Interface.GetIpcSubscriber<Vector3, Vector3, bool, CancellationToken, Task<List<Vector3>>>($"{Name}.Nav.PathfindCancelable");
        _navIsAutoLoad = Service.Interface.GetIpcSubscriber<bool>($"{Name}.Nav.IsAutoLoad");
        _navSetAutoLoad = Service.Interface.GetIpcSubscriber<bool, object>($"{Name}.Nav.SetAutoLoad");
        _queryMeshNearestPoint = Service.Interface.GetIpcSubscriber<Vector3, float, float, Vector3?>($"{Name}.Query.Mesh.NearestPoint");
        _queryMeshPointOnFloor = Service.Interface.GetIpcSubscriber<Vector3, bool, float, Vector3?>($"{Name}.Query.Mesh.PointOnFloor");
        _pathMoveTo = Service.Interface.GetIpcSubscriber<List<Vector3>, bool, object>($"{Name}.Path.MoveTo");
        _pathStop = Service.Interface.GetIpcSubscriber<object>($"{Name}.Path.Stop");
        _pathIsRunning = Service.Interface.GetIpcSubscriber<bool>($"{Name}.Path.IsRunning");
        _pathNumWaypoints = Service.Interface.GetIpcSubscriber<int>($"{Name}.Path.NumWaypoints");
        _pathGetMovementAllowed = Service.Interface.GetIpcSubscriber<bool>($"{Name}.Path.GetMovementAllowed");
        _pathSetMovementAllowed = Service.Interface.GetIpcSubscriber<bool, object>($"{Name}.Path.SetMovementAllowed");
        _pathGetAlignCamera = Service.Interface.GetIpcSubscriber<bool>($"{Name}.Path.GetAlignCamera");
        _pathSetAlignCamera = Service.Interface.GetIpcSubscriber<bool, object>($"{Name}.Path.SetAlignCamera");
        _pathGetTolerance = Service.Interface.GetIpcSubscriber<float>($"{Name}.Path.GetTolerance");
        _pathSetTolerance = Service.Interface.GetIpcSubscriber<float, object>($"{Name}.Path.SetTolerance");
        _pathfindAndMoveTo = Service.Interface.GetIpcSubscriber<Vector3, bool, bool>($"{Name}.SimpleMove.PathfindAndMoveTo");
        _pathfindInProgress = Service.Interface.GetIpcSubscriber<bool>($"{Name}.SimpleMove.PathfindInProgress");
        _pathListWaypoints = Service.Interface.GetIpcSubscriber<List<Vector3>>($"{Name}.Path.ListWaypoints");
        _pathMoveToOwned = Service.Interface.GetIpcSubscriber<List<Vector3>, bool, string, object>($"{Name}.Path.MoveToOwned");
        _pathStopIfOwner = Service.Interface.GetIpcSubscriber<string, bool>($"{Name}.Path.StopIfOwner");
        _pathfindAndMoveToOwned = Service.Interface.GetIpcSubscriber<Vector3, bool, string, bool>($"{Name}.SimpleMove.PathfindAndMoveToOwned");
    }

    public bool IsEnabled => _navIsReady.HasFunction;

    public bool IsReady() => _navIsReady.HasFunction && _navIsReady.InvokeFunc();
    public float BuildProgress() => _navBuildProgress.HasFunction ? _navBuildProgress.InvokeFunc() : 0;
    public void Reload() { if (_navReload.HasFunction) _navReload.InvokeFunc(); }
    public void Rebuild() { if (_navRebuild.HasFunction) _navRebuild.InvokeFunc(); }
    public void PathfindCancelAll() { if (_navPathfindCancelAll.HasAction) _navPathfindCancelAll.InvokeAction(); }
    public Task<List<Vector3>>? Pathfind(Vector3 from, Vector3 to, bool fly = false)
        => _navPathfind.HasFunction ? _navPathfind.InvokeFunc(from, to, fly) : null;
    /// <summary>取消只影響這一筆（Nav.PathfindCancelAll 會連別的插件的尋路一起取消）；舊版 vnavmesh 沒有這個端點時退回不可取消的 Nav.Pathfind。</summary>
    public Task<List<Vector3>>? PathfindCancelable(Vector3 from, Vector3 to, bool fly, CancellationToken cancel)
        => _navPathfindCancelable.HasFunction ? _navPathfindCancelable.InvokeFunc(from, to, fly, cancel) : Pathfind(from, to, fly);
    public bool IsAutoLoad() => _navIsAutoLoad.HasFunction && _navIsAutoLoad.InvokeFunc();
    public void SetAutoLoad(bool value) { if (_navSetAutoLoad.HasAction) _navSetAutoLoad.InvokeAction(value); }

    public Vector3? QueryMeshNearestPoint(Vector3 pos, float halfExtentXZ, float halfExtentY)
        => _queryMeshNearestPoint.HasFunction ? _queryMeshNearestPoint.InvokeFunc(pos, halfExtentXZ, halfExtentY) : null;
    public Vector3? QueryMeshPointOnFloor(Vector3 pos, bool allowUnlandable, float halfExtentXZ)
        => _queryMeshPointOnFloor.HasFunction ? _queryMeshPointOnFloor.InvokeFunc(pos, allowUnlandable, halfExtentXZ) : null;

    public void MoveTo(List<Vector3> waypoints, bool fly) { if (_pathMoveTo.HasAction) _pathMoveTo.InvokeAction(waypoints, fly); }
    public void Stop() { if (_pathStop.HasAction) _pathStop.InvokeAction(); }
    public bool IsRunning() => _pathIsRunning.HasFunction && _pathIsRunning.InvokeFunc();
    public int NumWaypoints() => _pathNumWaypoints.HasFunction ? _pathNumWaypoints.InvokeFunc() : 0;
    public bool GetMovementAllowed() => _pathGetMovementAllowed.HasFunction && _pathGetMovementAllowed.InvokeFunc();
    public void SetMovementAllowed(bool value) { if (_pathSetMovementAllowed.HasAction) _pathSetMovementAllowed.InvokeAction(value); }
    public bool GetAlignCamera() => _pathGetAlignCamera.HasFunction && _pathGetAlignCamera.InvokeFunc();
    public void SetAlignCamera(bool value) { if (_pathSetAlignCamera.HasAction) _pathSetAlignCamera.InvokeAction(value); }
    public float GetTolerance() => _pathGetTolerance.HasFunction ? _pathGetTolerance.InvokeFunc() : 0;
    public void SetTolerance(float tolerance) { if (_pathSetTolerance.HasAction) _pathSetTolerance.InvokeAction(tolerance); }

    public bool PathfindAndMoveTo(Vector3 pos, bool fly) => _pathfindAndMoveTo.HasFunction && _pathfindAndMoveTo.InvokeFunc(pos, fly);
    public bool PathfindInProgress() => _pathfindInProgress.HasFunction && _pathfindInProgress.InvokeFunc();
    /// <summary>目前路徑剩下的路徑點（最後一個＝終點）；端點不存在回 null。</summary>
    public List<Vector3>? ListWaypoints() => _pathListWaypoints.HasFunction ? _pathListWaypoints.InvokeFunc() : null;

    /// <summary>vnavmesh 有帶擁有者的一組端點（送路徑與只停自己的成對出現才用）。</summary>
    public bool HasOwnedEndpoints => _pathStopIfOwner.HasFunction && _pathMoveToOwned.HasAction && _pathfindAndMoveToOwned.HasFunction;

    // 以下三支：有帶擁有者的端點就用（只停擁有者是 visland 的路徑、排隊或算路中的請求，別的插件的不碰）；舊版 vnavmesh 退回原本的做法。
    public void MoveToOwned(List<Vector3> waypoints, bool fly) {
        if (HasOwnedEndpoints)
            _pathMoveToOwned.InvokeAction(waypoints, fly, Owner);
        else
            MoveTo(waypoints, fly);
    }

    public bool PathfindAndMoveToOwned(Vector3 pos, bool fly)
        => HasOwnedEndpoints ? _pathfindAndMoveToOwned.InvokeFunc(pos, fly, Owner) : PathfindAndMoveTo(pos, fly);

    /// <returns>false＝舊版 vnavmesh 沒有這支端點、什麼都沒做，呼叫端照自己原本的停法。</returns>
    public bool TryStopOwned() {
        if (!_pathStopIfOwner.HasFunction)
            return false;
        _pathStopIfOwner.InvokeFunc(Owner);
        return true;
    }

    /// <summary>停掉自己送出的移動：還在算的尋路先取消（只送 Path.Stop 攔不住算完後才開走的那一筆），再停已在走的路徑。</summary>
    public void StopMovement() {
        if (PathfindInProgress())
            PathfindCancelAll();
        if (IsRunning())
            Stop();
    }
}
