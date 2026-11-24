using System;
using System.Numerics;

namespace Jelly3D
{
    /// <summary>
    /// 切换图片时的果冻弹跳：三个欠阻尼弹簧。
    /// x = 按深度左右甩，z = 按深度前后弹（推拉），q = 整体压扁/拉长。
    /// </summary>
    public sealed class JellySpring
    {
        public float X, VX, Z, VZ, Q, VQ;
        AnimPreset _preset = Presets.Anim[0];

        public void SetPreset(AnimPreset p) => _preset = p ?? Presets.Anim[0];

        public void Kick(int dir, float amount)
        {
            var p = _preset;
            if (!p.Enabled || amount <= 0) return;
            X = dir * p.X * amount; VX = dir * p.VX * amount;
            Z = p.Z * amount;       VZ = p.VZ * amount;
            Q = p.Q * amount;       VQ = p.VQ * amount;
        }

        public void Step(float dt)
        {
            dt = Math.Min(dt, 0.05f);
            var p = _preset.Enabled ? _preset : Presets.Anim[0];
            for (int i = 0; i < 4; i++)
            {
                Spring(ref X, ref VX, p.SX, dt / 4);
                Spring(ref Z, ref VZ, p.SZ, dt / 4);
                Spring(ref Q, ref VQ, p.SQ, dt / 4);
            }
        }

        public bool IsActive =>
            MathF.Abs(X) > 1e-4f || MathF.Abs(VX) > 1e-3f ||
            MathF.Abs(Z) > 1e-4f || MathF.Abs(VZ) > 1e-3f ||
            MathF.Abs(Q) > 1e-4f || MathF.Abs(VQ) > 1e-3f;

        static void Spring(ref float pos, ref float vel, Vector2 kz, float dt)
        {
            float k = kz.X, zeta = kz.Y;
            vel += (-k * pos - 2 * zeta * MathF.Sqrt(k) * vel) * dt;
            pos += vel * dt;
        }
    }

    /// <summary>
    /// 视差的“视角”：把输入（鼠标 / 陀螺仪 / 手柄 / 头部位置）平滑成 -1..1 的观察方向。
    /// </summary>
    public sealed class ParallaxMotion
    {
        public Vector2 Target;      // -1..1
        public Vector2 Current;     // 平滑后的值
        public float Time;

        public void Step(float dt, float smooth, bool auto, bool recording, float recordPhase)
        {
            Time += dt;
            var t = Target;
            float k = 1f - MathF.Pow(1f - Math.Clamp(smooth, 0f, 1f), dt * 60f);
            if (auto || recording)
            {
                float a = recording ? recordPhase * MathF.PI * 2f : Time * 0.8f;
                t = new Vector2(MathF.Sin(a) * 0.9f, MathF.Cos(a) * 0.6f);
                if (recording) k = 1f;
            }
            Current += (t - Current) * k;
        }

        public float ZoomSignal(bool auto, bool recording) =>
            auto || recording ? 0.5f + 0.5f * MathF.Sin(Time * 1.3f) : MathF.Min(1f, Current.Length());
    }
}
