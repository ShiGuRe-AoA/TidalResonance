using System.Collections.Generic;
using Unity.AI.Navigation;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Tilemaps;

namespace TidalResonance.Navigation
{
    /// <summary>One active map. Its surface and navigation agents live with the map scene.</summary>
    [DefaultExecutionOrder(-500)]
    [DisallowMultipleComponent]
    public sealed class WorldMap : MonoBehaviour
    {
        public static WorldMap Instance { get; private set; }

        [SerializeField] private NavMeshSurface surface;
        [InspectorName("Navigation Grid"), Tooltip("只读取 Grid 的单元尺寸与缩放，无需绘制瓦片。")]
        [SerializeField] private Tilemap ground;
        [Tooltip("世界 XY 采样矩形。默认范围对应主地图 BaseMap 的外接矩形。")]
        [SerializeField] private Rect sampleArea = new Rect(-37.76f, -11.52f, 65.6f, 58.88f);
        [SerializeField, HideInInspector] private NavMeshData gridBake;
        [SerializeField, Min(0.01f)] private float sampleRadius = 0.6f;
        [SerializeField, Min(0.01f)] private float agentSpeed = 2.2f;

        private readonly HashSet<NavMeshAgent> agents = new HashSet<NavMeshAgent>();
        private NavMeshData generatedData;

        public NavMeshSurface Surface => surface;
        public NavMeshData Data => surface ? surface.navMeshData : null;
        public bool IsReady => Instance == this && surface && surface.isActiveAndEnabled && Data;
        public Rect SampleArea => sampleArea;
        public bool HasGridBake => gridBake && Data == gridBake;
        public GridSample ScanGrid()
        {
#if UNITY_EDITOR
            // In edit mode the runtime bridge markers have not opened their cells yet.
            if (!Application.isPlaying)
            {
                var bridges = FindObjectsByType<BridgePassage>(FindObjectsSortMode.None);
                try
                {
                    foreach (var bridge in bridges)
                        if (bridge.enabled && bridge.gameObject.scene == gameObject.scene) bridge.Apply();
                    return TileNavigation.Scan(surface, ground, sampleArea);
                }
                finally
                {
                    foreach (var bridge in bridges)
                        if (bridge.enabled && bridge.gameObject.scene == gameObject.scene) bridge.Restore();
                }
            }
#endif
            return TileNavigation.Scan(surface, ground, sampleArea);
        }

#if UNITY_EDITOR
        public NavMeshData BuildGridPreview(out GridSample sample)
        {
            sample = ScanGrid();
            return TileNavigation.Build(surface, sample);
        }

        public void SetGridBake(NavMeshData data)
        {
            surface.RemoveData();
            surface.navMeshData = gridBake = data;
            if (surface.isActiveAndEnabled) surface.AddData();
        }
#endif

        public int AgentTypeId => surface.agentTypeID;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetInstance() => Instance = null;

        private void OnEnable()
        {
            if (!surface || (Instance && Instance != this))
            {
                Debug.LogError("WorldMap requires its own surface and only one active instance.", this);
                if (surface && surface.transform.IsChildOf(transform)) surface.enabled = false;
                enabled = false;
                return;
            }

            Instance = this;
            surface.enabled = true;
            if (ground && !HasGridBake && !generatedData && !RebuildGrid())
            {
                Debug.LogWarning("WorldMap 无法生成导航网格，请检查采样范围、格子尺寸和 SceneObjects。", this);
                surface.enabled = false;
                return;
            }
            surface.AddData();
        }

        private void OnDisable()
        {
            if (Instance != this) return;
            Instance = null;
            foreach (var agent in agents)
                if (agent) DestroyAgent(agent);
            agents.Clear();
            if (surface) surface.enabled = false;
        }

        private void OnDestroy()
        {
            if (generatedData) Destroy(generatedData);
        }

        private NavMeshQueryFilter Filter(int mask) =>
            new NavMeshQueryFilter { agentTypeID = AgentTypeId, areaMask = mask };

        public bool TrySample(Vector2 position, out NavMeshHit hit, int areaMask = NavMesh.AllAreas)
        {
            hit = default;
            if (!IsReady) return false;
            var point = new Vector3(position.x, position.y, surface.transform.position.z);
            return NavMesh.SamplePosition(point, out hit, sampleRadius, Filter(areaMask));
        }

        /// <summary>Only complete paths succeed. The caller may reuse the same path buffer.</summary>
        public bool TryCalculatePath(Vector2 start, Vector2 goal, NavMeshPath path,
            int areaMask = NavMesh.AllAreas)
        {
            if (path == null) return false;
            path.ClearCorners();
            if (TrySample(start, out var from, areaMask) && TrySample(goal, out var to, areaMask)
                && NavMesh.CalculatePath(from.position, to.position, Filter(areaMask), path)
                && path.status == NavMeshPathStatus.PathComplete) return true;
            path.ClearCorners();
            return false;
        }

        /// <summary>Independent XY proxy. Return it via ReleaseAgent when the caller finishes.</summary>
        public bool TryAcquireAgent(Vector2 start, out NavMeshAgent agent, int areaMask = NavMesh.AllAreas)
        {
            agent = null;
            if (!TrySample(start, out var hit, areaMask)) return false;
            var proxy = new GameObject("Navigation Agent");
            proxy.SetActive(false);
            proxy.transform.SetParent(transform, false);
            proxy.transform.position = hit.position;
            var candidate = proxy.AddComponent<NavMeshAgent>();
            candidate.agentTypeID = AgentTypeId;
            candidate.areaMask = areaMask;
            candidate.speed = agentSpeed;
            candidate.updateRotation = false;
            candidate.updateUpAxis = false;
            proxy.SetActive(true);
            if (!candidate.isOnNavMesh)
            {
                DestroyAgent(candidate);
                return false;
            }

            agents.Add(candidate);
            agent = candidate;
            return true;
        }

        public bool TrySetDestination(NavMeshAgent agent, Vector2 goal)
        {
            return agent && agents.Contains(agent) && agent.isActiveAndEnabled && agent.isOnNavMesh
                && TrySample(goal, out var hit, agent.areaMask) && agent.SetDestination(hit.position);
        }

        public void ReleaseAgent(NavMeshAgent agent)
        {
            if (agents.Remove(agent) && agent) DestroyAgent(agent);
        }

        private static void DestroyAgent(NavMeshAgent agent)
        {
            agent.gameObject.SetActive(false);
            Destroy(agent.gameObject);
        }

        /// <summary>Rebuild between batches of agents. Leave the old map intact on build failure.</summary>
        public bool RebuildGrid()
        {
            if (!Application.isPlaying || Instance != this || agents.Count != 0) return false;
            var data = TileNavigation.Build(surface, ScanGrid());
            if (!data) return false;
            surface.RemoveData();
            if (generatedData) Destroy(generatedData);
            generatedData = data;
            surface.navMeshData = data;
            surface.enabled = true;
            surface.AddData();
            return true;
        }
    }
}
