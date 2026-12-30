using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
namespace PowderGif;

sealed partial class MainWindow
{
    static readonly string[] bones = ["", "j_kao", "j_sebo_c", "j_kosi", "j_te_l", "j_te_r", "j_asi_d_l", "j_asi_d_r"];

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
        Slider(L.T("播放延迟（秒）","Delay (s)"),fx.Delay,0,60,(f,v)=>f with { Delay=v });
        Slider(L.T("周期（秒）","Period (s)"),fx.Seconds,.25f,60,(f,v)=>f with { Seconds=v });
        int turns=fx.Turns, orbit=fx.Orbit;
        if (ImGui.SliderInt(L.T("每周期自转","Spin turns"),ref turns,-3,3,"%d",ImGuiSliderFlags.AlwaysClamp)) Set(f=>f with {Turns=turns});
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("固定图绕载体 Z 轴旋转，倾斜摆放时会随之翻滚。", "Fixed images spin around the target Z axis and tumble when tilted."));
        if (ImGui.SliderInt(L.T("每周期环绕","Orbit turns"),ref orbit,-3,3,"%d",ImGuiSliderFlags.AlwaysClamp))
        {
            Set(f=>f with {Orbit=orbit});
            if (orbit!=0) foreach(var l in Selection) l.Spatial=l.Spatial with { Fixed=true };
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("绕载体 Y 轴转动。先设置 X 或 Z 偏移，环绕会开启固定朝向。","Revolves around Y. Offset X or Z first. Orbit enables fixed orientation."));
        Slider(L.T("上下浮动（米）","Bob (m)"),fx.Bob,0,3,(f,v)=>f with { Bob=v });
        Slider(L.T("呼吸缩放","Pulse"),fx.Pulse,0,.95f,(f,v)=>f with { Pulse=v });
        int index=Array.IndexOf(bones,fx.Bone);
        if (ImGui.Combo(L.T("骨骼绑定","Attachment"),ref index,[L.T("载体原点","Root"),L.T("头","Head"),L.T("上背","Upper back"),L.T("腰","Waist"),L.T("左手","Left hand"),L.T("右手","Right hand"),L.T("左脚","Left foot"),L.T("右脚","Right foot")],8))
            Set(f=>f with { Bone=bones[index] });
        string bone=fx.Bone;
        if (ImGui.InputText(L.T("骨骼名称","Bone name"),ref bone,32) && (fx with { Bone=bone }).Valid)
            Set(f=>f with {Bone=bone});
        if (focusLayer.Plan is {} plan && fx.Motion)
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
