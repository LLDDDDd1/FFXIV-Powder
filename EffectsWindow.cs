using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
namespace PowderGif;

sealed partial class MainWindow
{
    static readonly (int Id, string Key)[] bindPoints =
    [
        (0, ""), (25, "25"), (1, "j_kao"), (28, "j_sebo_c"), (31, "j_kosi"),
        (7, "j_ude_a_l"), (6, "j_ude_a_r"), (33, "j_te_l"), (32, "j_te_r"), (35, "j_asi_d_l"), (34, "j_asi_d_r")
    ];

    void DrawEffects()
    {
        DrawLayers();
        if (Chosen is not {} active) { ImGui.TextWrapped(L.T("请先添加图片。", "Add an image first.")); return; }
        DrawSpatialCanvas(Math.Clamp(Room() - 400, 160, 440));
        if (Chosen is not {} focusLayer) return;
        var fx = focusLayer.Spatial.Fx;
        using var width = ImRaii.ItemWidth(-135 * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        if (ImGui.SmallButton(L.T("从头预览", "Restart"))) clock.Restart();
        ImGui.SameLine();
        if (ImGui.SmallButton(L.T("重置特效", "Reset effects"))) Set(_ => new());
        ImGui.SameLine();
        ImGui.TextDisabled(L.T($"编辑第 {selected+1} 张及所选图", $"Editing #{selected+1} and selection"));
        void Set(Func<Effects,Effects> change)
        {
            foreach (var l in Selection) l.Spatial = l.Spatial with { Fx = change(l.Spatial.Fx) };
            Changed();
        }
        void Slider(string label,float value,float min,float max,Func<Effects,float,Effects> change)
        {
            if (ImGui.SliderFloat(label,ref value,min,max,"%.2f",ImGuiSliderFlags.AlwaysClamp))
                Set(f=>change(f,value));
        }
        Slider(L.T("不透明度","Opacity"),fx.Alpha,0,1,(f,v)=>f with { Alpha=v });
        Slider(L.T("自发光","Emission"),fx.Glow,0,8,(f,v)=>f with { Glow=v });
        int[] values=[0,2,4,1];
        int mode=Array.IndexOf(values,fx.Blend);
        if (ImGui.Combo(L.T("混合模式","Blend mode"),ref mode,[L.T("正常","Normal"),L.T("叠加发光","Add"),L.T("滤色","Screen"),L.T("正片叠底","Multiply")],4))
            Set(f=>f with {Blend=values[mode]});
        int emit=fx.EmitMode;
        if (ImGui.Combo(L.T("发射模式","Emitter mode"),ref emit,[L.T("关闭","Off"),L.T("向下飘落","Fall"),L.T("向上飘散","Rise")],3))
        {
            Set(f=>f with { EmitMode=emit });
            if (emit!=0)
            {
                foreach (var l in Selection)
                    if (Math.Abs(l.Height-.94f)<.001f) l.Height=emit==1?2.4f:.2f;
                frameScene=true;
            }
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("把当前图层变成粒子发射器。多个图层可独立设置不同起点与方向。",
            "Turn this layer into a particle emitter. Each layer can have its own spawn origin and direction."));
        if (fx.Emitting)
        {
            if (Selection.Any(l=>l.Sheet?.Parts>1))
            {
                using var warn=ImRaii.PushColor(ImGuiCol.Text,Dalamud.Interface.Colors.ImGuiColors.DalamudOrange);
                ImGui.TextWrapped(L.T("所选包含超过 127 帧的长动图，发射模式仅支持静态图和短动图。",
                    "Animations over 127 frames are not supported in emitter mode."));
            }
            Slider(L.T("密度（个/秒）","Rate (/s)"),fx.EmitRate,.5f,15,(f,v)=>f with { EmitRate=v });
            Slider(L.T("散布范围（米）","Spread (m)"),fx.EmitSpread,0,4,(f,v)=>f with { EmitSpread=v });
            Slider(L.T("飘动速度（米/秒）","Speed (m/s)"),fx.EmitSpeed,.15f,4,(f,v)=>f with { EmitSpeed=v });
            Slider(L.T("飘动距离（米）","Distance (m)"),fx.EmitDistance,.3f,6,(f,v)=>f with { EmitDistance=v });
            bool trail=fx.EmitTrail;
            if (ImGui.Checkbox(L.T("移动时留尾迹","Leave trail when moving"),ref trail))
                Set(f=>f with { EmitTrail=trail });
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("勾选后粒子留在世界空间继续飘动，走动会拖出尾迹；取消则跟随载体移动。",
                "Particles stay in world space and leave a trail when moving. Uncheck to move with the target."));
        }
        Slider(L.T("播放延迟（秒）","Delay (s)"),fx.Delay,0,60,(f,v)=>f with { Delay=v });
        if (!fx.Emitting || fx.Turns!=0)
            Slider(L.T("周期（秒）","Period (s)"),fx.Seconds,.25f,60,(f,v)=>f with { Seconds=v });
        int turns=fx.Turns, orbit=fx.Orbit;
        if (ImGui.SliderInt(L.T("每周期自转","Spin turns"),ref turns,-3,3,"%d",ImGuiSliderFlags.AlwaysClamp)) Set(f=>f with {Turns=turns});
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("固定图绕载体 Z 轴旋转，倾斜摆放时会随之翻滚。", "Fixed images spin around the target Z axis and tumble when tilted."));
        if (!fx.Emitting)
        {
            if (ImGui.SliderInt(L.T("每周期环绕","Orbit turns"),ref orbit,-3,3,"%d",ImGuiSliderFlags.AlwaysClamp))
            {
                Set(f=>f with {Orbit=orbit});
                if (orbit!=0) foreach(var l in Selection) l.Spatial=l.Spatial with { Fixed=true };
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("绕载体 Y 轴转动。先设置 X 或 Z 偏移，环绕会开启固定朝向。","Revolves around Y. Offset X or Z first. Orbit enables fixed orientation."));
            Slider(L.T("上下浮动（米）","Bob (m)"),fx.Bob,0,3,(f,v)=>f with { Bob=v });
            Slider(L.T("呼吸缩放","Pulse"),fx.Pulse,0,.95f,(f,v)=>f with { Pulse=v });
        }
        int currentBind = fx.BindId;
        int index = Array.FindIndex(bindPoints, b => b.Id == currentBind);
        string[] bindLabels =
        [
            L.T("载体原点", "Root"),
            L.T("头顶 (#25)", "Top of head (#25)"),
            L.T("脸 / 头 (#1)", "Head (#1)"),
            L.T("胸 / 上背 (#28)", "Chest (#28)"),
            L.T("腰 (#31)", "Waist (#31)"),
            L.T("左肩 (#7)", "Left shoulder (#7)"),
            L.T("右肩 (#6)", "Right shoulder (#6)"),
            L.T("左手 (#33)", "Left hand (#33)"),
            L.T("右手 (#32)", "Right hand (#32)"),
            L.T("左脚 (#35)", "Left foot (#35)"),
            L.T("右脚 (#34)", "Right foot (#34)"),
        ];
        void ApplyBind(int newId, string key)
        {
            foreach (var l in Selection)
            {
                bool wasRoot = l.Spatial.Fx.BindId == 0;
                l.Spatial = l.Spatial with { Fx = l.Spatial.Fx with { Bone = key } };
                if (!l.Spatial.Fx.Emitting)
                {
                    if (wasRoot && newId > 0 && Math.Abs(l.Height - .94f) < .001f) l.Height = 0;
                    else if (!wasRoot && newId == 0 && Math.Abs(l.Height) < .001f) l.Height = .94f;
                }
            }
            Changed();
        }
        if (ImGui.Combo(L.T("骨骼挂点", "Attachment"), ref index, bindLabels, bindLabels.Length))
            ApplyBind(bindPoints[index].Id, bindPoints[index].Key);
        int customId = Math.Max(0, currentBind);
        if (ImGui.InputInt(L.T("挂点编号", "Bind point ID"), ref customId))
        {
            customId = Math.Clamp(customId, 0, 255);
            int preset = Array.FindIndex(bindPoints, b => b.Id == customId);
            ApplyBind(customId, preset >= 0 ? bindPoints[preset].Key : customId.ToString());
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("0 为载体原点；常用编号：1 脸、25 头顶、28 胸背、29 身体中心、31 腰、32/33 右左手、34/35 右左脚。挂在骨骼上时高度 0 即骨骼本身位置。",
            "0 = root. Common IDs: 1 head, 25 top of head, 28 chest, 29 center, 31 waist, 32/33 R/L hand, 34/35 R/L foot. Height 0 centers directly on the bone."));
        if (fx.Emitting)
        {
            int emitters=layers.Count(l=>l.Spatial.Fx.Emitting);
            ImGui.TextDisabled(L.T($"单颗持续约 {fx.EmitLife/30f:0.0} 秒 · 并发上限 {fx.EmitChildren(emitters)} · 可在「3D 摆放」页调整起点",
                $"Lifetime ~{fx.EmitLife/30f:0.0} s · Max {fx.EmitChildren(emitters)} live · Move origin in 3D Layout"));
        }
        else if (focusLayer.Plan is {} plan && fx.Motion)
            ImGui.TextDisabled(L.T($"按动画循环对齐，实际周期约 {fx.Period(fx.Plan(plan).End)/30f:0.00} 秒。", $"Period aligned to loop, about {fx.Period(fx.Plan(plan).End)/30f:0.00} s."));
        ImGui.TextWrapped(L.T("自发光和混合效果以游戏为准。预览以绑定点为原点，不模拟骨骼动作。宠物骨骼名可能不同。",
            "Check glow and blending in game. Preview uses the bone as origin without skeletal motion. Minion bone names vary."));
    }

    Surface AnimatedPlane(View3D view, Layer l, float anchor)
    {
        var pose=l.Spatial;
        var fx=pose.Fx;
        var plane=Surface.Create(view,l.Center,l.Box.Size,pose,anchor);
        if (!fx.Motion || l.Plan is not {} plan) return plane;
        int end=fx.Plan(plan).End;
        float t=(float)(Math.Max(0,clock.Elapsed.TotalSeconds*30-fx.Start)%end)/fx.Period(end);
        float scale=1+fx.Pulse*fx.Wave(t);
        var rotation=Matrix4x4.CreateFromAxisAngle(pose.Fixed?Vector3.UnitZ:plane.Normal,MathF.Tau*fx.Turns*t);
        var origin=pose.Fixed?l.Center:new Vector3(0,anchor,0);
        return plane with {
            Center=fx.Position(origin,t)+Vector3.TransformNormal(plane.Center-origin,rotation)*scale,
            Right=Vector3.TransformNormal(plane.Right,rotation)*scale,
            Up=Vector3.TransformNormal(plane.Up,rotation)*scale
        };
    }
}
