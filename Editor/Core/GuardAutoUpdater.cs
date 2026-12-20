using System;
using UnityEditor;
using UnityEngine;

namespace PenetrationPrevention.Editor
{
    /// <summary>
    /// Debounced automatic refit/re-analyze scheduler so edits to sliders/toggles
    /// immediately update colliders, PhysBone rules, and SceneView without clicking a manual button.
    /// </summary>
    [InitializeOnLoad]
    public static class GuardAutoUpdater
    {
        private static PhysBonePenetrationGuard _pendingGuard;
        private static bool _pendingRefitColliders;
        private static bool _pendingAnalyzePhysBones;
        private static double _executeAtTime;

        public static event Action<PhysBonePenetrationGuard> OnAutoUpdated;

        static GuardAutoUpdater()
        {
            EditorApplication.update += Tick;
        }

        public static bool HasPendingUpdate => _pendingGuard != null && (_pendingRefitColliders || _pendingAnalyzePhysBones);

        public static void Schedule(
            PhysBonePenetrationGuard guard,
            bool refitColliders,
            bool analyzePhysBones,
            double delaySeconds = 0.12)
        {
            if (guard == null || !guard.settings.autoUpdateOnEdit) return;
            if (!refitColliders && !analyzePhysBones) return;

            if (_pendingGuard != null && _pendingGuard != guard)
            {
                FlushNow();
            }

            _pendingGuard = guard;
            _pendingRefitColliders |= refitColliders;
            _pendingAnalyzePhysBones |= analyzePhysBones;
            _executeAtTime = EditorApplication.timeSinceStartup + delaySeconds;
        }

        public static void FlushNow()
        {
            if (_pendingGuard == null) return;
            ExecutePending();
        }

        private static void Tick()
        {
            if (_pendingGuard == null) return;
            if (EditorApplication.timeSinceStartup < _executeAtTime) return;
            ExecutePending();
        }

        private static void ExecutePending()
        {
            var guard = _pendingGuard;
            bool doRefit = _pendingRefitColliders;
            bool doAnalyze = _pendingAnalyzePhysBones;

            _pendingGuard = null;
            _pendingRefitColliders = false;
            _pendingAnalyzePhysBones = false;

            if (guard == null || EditorApplication.isPlayingOrWillChangePlaymode) return;

            // Preserve active Test Pose preview seamlessly: StopPreview restores EVERY bone & outfit synchronously on the same frame!
            bool wasPreview = PenetrationSimulator.IsPreviewActive && PenetrationSimulator.ActiveGuard == guard;
            TestPosePreset savedPose = PenetrationSimulator.CurrentPose;
            float savedBlend = PenetrationSimulator.PoseBlend;

            if (wasPreview)
            {
                PenetrationSimulator.StopPreview();
            }

            try
            {
                Undo.RecordObject(guard, "貫通ガード自動更新");
                if (doRefit)
                {
                    MeshColliderFitter.AutoFitColliders(guard, preserveManualOverrides: true);
                }
                if (doAnalyze)
                {
                    PhysBoneAnalyzer.AnalyzeAllPhysBones(guard, preserveExistingManualRules: true);
                }
                EditorUtility.SetDirty(guard);
            }
            finally
            {
                if (wasPreview)
                {
                    PenetrationSimulator.BeginOrUpdatePreview(guard, savedPose, savedBlend, runScan: true);
                }
            }

            OnAutoUpdated?.Invoke(guard);
            SceneView.RepaintAll();
        }
    }
}
