using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;

namespace PowderGif;

sealed partial class MainWindow
{
    readonly SceneHistory history = new();
    bool live;
    long refreshAt;
    Scene? pending;

    Scene Snapshot() => new() { Name = name, Audio = audio, Target = target,
        Selected = selected, Layers = layers.ConvertAll(l => l.Spec) };

    void ResetHistory()
    {
        history.Clear();
        refreshAt = 0;
    }

    void CleanProjects()
    {
        var roots = new[] { StorageRoot(), Plugin.Interface.GetPluginConfigDirectory() }
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var used = new List<string>();
        used.AddRange(layers.Select(l => l.Source));
        if (audio != null) used.Add(audio.Source);
        if (previous is { } prev)
        {
            used.AddRange(prev.Layers.Select(l => l.Source));
            if (prev.Audio != null) used.Add(prev.Audio.Source);
        }
        if (config.Scene is { } saved)
        {
            used.AddRange(saved.Layers.Select(l => l.Source));
            if (saved.Audio != null) used.Add(saved.Audio.Source);
        }
        used.AddRange(history.Sources());
        _ = Task.Run(() => { foreach (var root in roots) Project.Clean(root, used); });
    }

    void RestoreScene(Scene s)
    {
        if (layers.Select(l => l.Source).SequenceEqual(s.Layers.Select(l => l.Source)))
        {
            StopPreview();
            (name, audio, target) = (s.Name, s.Audio, s.Target);
            targetGroup = target.Pet ? 1 : 0;
            for (int i=0; i<layers.Count; i++)
            {
                var l = layers[i];
                var spec = s.Layers[i];
                bool reload = spec.Brightness != l.Brightness || spec.Brightness != l.Baked || l.Sheet == null;
                (l.Speed,l.Size,l.X,l.Height,l.Brightness,l.Spatial) =
                    (spec.Speed,spec.Size,spec.X,spec.Height,spec.Brightness,spec.Spatial);
                if (reload) Load(l); else l.Replan();
            }
            Changed();
        }
        else Show(s.Name, s.Layers, true, s.Audio, s.Target);
        Single(Math.Clamp(s.Selected, 0, Math.Max(0, layers.Count - 1)));
        Keep();
        QueueRefresh();
    }

    void QueueRefresh() => refreshAt = live && layers.Count > 0 ? Environment.TickCount64 + 530 : 0;

    void Record()
    {
        if (history.Record(Snapshot())) QueueRefresh();
    }

    bool Shortcut(ImGuiKey key) => ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows)
        && !ImGui.GetIO().WantTextInput && !ImGui.IsAnyItemActive() && working == null && ImGui.IsKeyPressed(key, false);

    void EditBar()
    {
        var io = ImGui.GetIO();
        bool ctrl = io.KeyCtrl && !io.KeyAlt;
        if (pending is { } loaded && working == null)
        {
            pending = null;
            RestoreScene(loaded);
            CleanProjects();
        }
        if (!ImGui.IsAnyItemActive() && working == null) Record();
        if (Chosen != null && ctrl && !io.KeyShift && Shortcut(ImGuiKey.D)) Duplicate(false);
        using (ImRaii.Disabled(working != null))
        {
            using (ImRaii.Disabled(!history.CanUndo))
                if ((ImGui.Button(L.T("撤销", "Undo")) || ctrl && !io.KeyShift && Shortcut(ImGuiKey.Z)) && history.CanUndo)
                    RestoreScene(history.Undo());
            ImGui.SameLine();
            using (ImRaii.Disabled(!history.CanRedo))
                if ((ImGui.Button(L.T("重做", "Redo")) || ctrl && (Shortcut(ImGuiKey.Y) || io.KeyShift && Shortcut(ImGuiKey.Z)))
                    && history.CanRedo) RestoreScene(history.Redo());
            ImGui.SameLine();
            if (ImGui.Button(L.T("打开工程", "Open project")))
                dialogs.OpenFileDialog(L.T("打开粉末工程", "Open Powder project"), "Powder{.powder}", (ok, files) =>
                {
                    if (!ok || files.Count == 0 || working != null) return;
                    var root = StorageRoot();
                    working = Task.Run(() =>
                    {
                        pending = Project.Open(files[0], root);
                        return L.T("已打开工程", "Project opened");
                    }, closing.Token);
                }, 1);
            ImGui.SameLine();
            using (ImRaii.Disabled(!Ready))
                if ((ImGui.Button(L.T("保存工程", "Save project")) || ctrl && Shortcut(ImGuiKey.S)) && Ready)
                {
                    var scene = Snapshot();
                    var title = string.Concat(name.Trim().Split(Path.GetInvalidFileNameChars()));
                    dialogs.SaveFileDialog(L.T("保存粉末工程", "Save Powder project"), "Powder{.powder}",
                        title.Length == 0 ? "Powder" : title, ".powder", (ok, dest) =>
                        {
                            if (!ok || working != null) return;
                            if (!dest.EndsWith(".powder", StringComparison.OrdinalIgnoreCase)) dest += ".powder";
                            working = Task.Run(() => { Project.Save(dest, scene, gallery.AudioPath); return L.T("已保存工程 ", "Project saved ") + dest; }, closing.Token);
                        });
                }
            using (ImRaii.Disabled(!config.Enable))
                if (ImGui.Checkbox(L.T("游戏内实时预览", "Live in game"), ref live)) QueueRefresh();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(L.T("需开启自动启用。停止编辑后会覆盖当前粉末模组并重绘，可能重新播放声音。关闭后保留最后效果。",
                    "Requires automatic activation. Writes to the Powder mod and redraws after editing. Audio may restart. The last effect stays applied."));
            ImGui.SameLine();
            bool visible = config.StayVisible;
            if (ImGui.Checkbox(L.T("隐藏游戏界面时仍显示", "Keep visible when HUD is hidden"), ref visible))
            {
                Plugin.Interface.UiBuilder.DisableUserUiHide = config.StayVisible = visible;
                Plugin.Interface.SavePluginConfig(config);
            }
        }
        if (!config.Enable) live = false;
        if (live && refreshAt != 0 && Environment.TickCount64 >= refreshAt && working == null && Ready
            && !ImGui.IsAnyItemActive() && !applyWhenLoaded)
        {
            refreshAt = 0;
            StopPreview();
            working = Run([..layers], name.Trim(), (p, s) => penumbra.Apply(p, s, closing.Token), true);
        }
    }
}
