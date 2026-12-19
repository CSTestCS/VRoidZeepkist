using System;

namespace VRoidZeepkist.Formats
{
    /// <summary>Minimal double-precision vector / quaternion math (Unity-free, so parsers can be unit tested).</summary>
    public struct V3
    {
        public double X, Y, Z;
        public V3(double x, double y, double z) { X = x; Y = y; Z = z; }
        public static V3 operator +(V3 a, V3 b) => new V3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static V3 operator -(V3 a, V3 b) => new V3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static V3 operator *(V3 a, double s) => new V3(a.X * s, a.Y * s, a.Z * s);
        public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
        public override string ToString() => $"({X:F4}, {Y:F4}, {Z:F4})";
    }

    public struct Q
    {
        public double X, Y, Z, W;
        public Q(double x, double y, double z, double w) { X = x; Y = y; Z = z; W = w; }
        public static readonly Q Identity = new Q(0, 0, 0, 1);

        public static Q operator *(Q a, Q b) => new Q(
            a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y,
            a.W * b.Y + a.Y * b.W + a.Z * b.X - a.X * b.Z,
            a.W * b.Z + a.Z * b.W + a.X * b.Y - a.Y * b.X,
            a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z);

        public Q Inverse() { double n = X * X + Y * Y + Z * Z + W * W; return new Q(-X / n, -Y / n, -Z / n, W / n); }

        public Q Normalized()
        {
            double n = Math.Sqrt(X * X + Y * Y + Z * Z + W * W);
            return n < 1e-12 ? Identity : new Q(X / n, Y / n, Z / n, W / n);
        }

        public static Q AxisAngle(double ax, double ay, double az, double degrees)
        {
            double h = degrees * Math.PI / 360.0;
            double s = Math.Sin(h);
            return new Q(ax * s, ay * s, az * s, Math.Cos(h));
        }

        /// <summary>FBX euler (degrees) to quaternion. Order enum follows FbxEuler::EOrder (0 = XYZ ...).
        /// "XYZ" means X is applied first, so the matrix is Rz*Ry*Rx.</summary>
        public static Q FromFbxEuler(double x, double y, double z, int order)
        {
            var qx = AxisAngle(1, 0, 0, x);
            var qy = AxisAngle(0, 1, 0, y);
            var qz = AxisAngle(0, 0, 1, z);
            switch (order)
            {
                case 1: return qy * qz * qx;  // XZY
                case 2: return qx * qz * qy;  // YZX
                case 3: return qz * qx * qy;  // YXZ
                case 4: return qy * qx * qz;  // ZXY
                case 5: return qx * qy * qz;  // ZYX
                default: return qz * qy * qx; // XYZ (and spheric)
            }
        }

        public V3 Rotate(V3 v)
        {
            // v' = q v q*
            double tx = 2 * (Y * v.Z - Z * v.Y);
            double ty = 2 * (Z * v.X - X * v.Z);
            double tz = 2 * (X * v.Y - Y * v.X);
            return new V3(
                v.X + W * tx + (Y * tz - Z * ty),
                v.Y + W * ty + (Z * tx - X * tz),
                v.Z + W * tz + (X * ty - Y * tx));
        }

        /// <summary>Rotation part of a column-major 4x4 matrix (m[col*4+row]) with possible scale.</summary>
        public static Q FromMatrix(double[] m)
        {
            double sx = Math.Sqrt(m[0] * m[0] + m[1] * m[1] + m[2] * m[2]);
            double sy = Math.Sqrt(m[4] * m[4] + m[5] * m[5] + m[6] * m[6]);
            double sz = Math.Sqrt(m[8] * m[8] + m[9] * m[9] + m[10] * m[10]);
            if (sx < 1e-12) sx = 1; if (sy < 1e-12) sy = 1; if (sz < 1e-12) sz = 1;
            double r00 = m[0] / sx, r10 = m[1] / sx, r20 = m[2] / sx;
            double r01 = m[4] / sy, r11 = m[5] / sy, r21 = m[6] / sy;
            double r02 = m[8] / sz, r12 = m[9] / sz, r22 = m[10] / sz;
            double tr = r00 + r11 + r22;
            Q q;
            if (tr > 0)
            {
                double s = Math.Sqrt(tr + 1.0) * 2;
                q = new Q((r21 - r12) / s, (r02 - r20) / s, (r10 - r01) / s, 0.25 * s);
            }
            else if (r00 > r11 && r00 > r22)
            {
                double s = Math.Sqrt(1.0 + r00 - r11 - r22) * 2;
                q = new Q(0.25 * s, (r01 + r10) / s, (r02 + r20) / s, (r21 - r12) / s);
            }
            else if (r11 > r22)
            {
                double s = Math.Sqrt(1.0 + r11 - r00 - r22) * 2;
                q = new Q((r01 + r10) / s, 0.25 * s, (r12 + r21) / s, (r02 - r20) / s);
            }
            else
            {
                double s = Math.Sqrt(1.0 + r22 - r00 - r11) * 2;
                q = new Q((r02 + r20) / s, (r12 + r21) / s, 0.25 * s, (r10 - r01) / s);
            }
            return q.Normalized();
        }

        public override string ToString() => $"({X:F4}, {Y:F4}, {Z:F4}, {W:F4})";
    }

    public static class M4
    {
        /// <summary>Column-major 4x4 multiply: a*b.</summary>
        public static double[] Mul(double[] a, double[] b)
        {
            var r = new double[16];
            for (int c = 0; c < 4; c++)
                for (int row = 0; row < 4; row++)
                {
                    double s = 0;
                    for (int k = 0; k < 4; k++) s += a[k * 4 + row] * b[c * 4 + k];
                    r[c * 4 + row] = s;
                }
            return r;
        }

        /// <summary>General 4x4 inverse (column-major).</summary>
        public static double[] Inverse(double[] m)
        {
            var inv = new double[16];
            inv[0] = m[5] * m[10] * m[15] - m[5] * m[11] * m[14] - m[9] * m[6] * m[15] + m[9] * m[7] * m[14] + m[13] * m[6] * m[11] - m[13] * m[7] * m[10];
            inv[4] = -m[4] * m[10] * m[15] + m[4] * m[11] * m[14] + m[8] * m[6] * m[15] - m[8] * m[7] * m[14] - m[12] * m[6] * m[11] + m[12] * m[7] * m[10];
            inv[8] = m[4] * m[9] * m[15] - m[4] * m[11] * m[13] - m[8] * m[5] * m[15] + m[8] * m[7] * m[13] + m[12] * m[5] * m[11] - m[12] * m[7] * m[9];
            inv[12] = -m[4] * m[9] * m[14] + m[4] * m[10] * m[13] + m[8] * m[5] * m[14] - m[8] * m[6] * m[13] - m[12] * m[5] * m[10] + m[12] * m[6] * m[9];
            inv[1] = -m[1] * m[10] * m[15] + m[1] * m[11] * m[14] + m[9] * m[2] * m[15] - m[9] * m[3] * m[14] - m[13] * m[2] * m[11] + m[13] * m[3] * m[10];
            inv[5] = m[0] * m[10] * m[15] - m[0] * m[11] * m[14] - m[8] * m[2] * m[15] + m[8] * m[3] * m[14] + m[12] * m[2] * m[11] - m[12] * m[3] * m[10];
            inv[9] = -m[0] * m[9] * m[15] + m[0] * m[11] * m[13] + m[8] * m[1] * m[15] - m[8] * m[3] * m[13] - m[12] * m[1] * m[11] + m[12] * m[3] * m[9];
            inv[13] = m[0] * m[9] * m[14] - m[0] * m[10] * m[13] - m[8] * m[1] * m[14] + m[8] * m[2] * m[13] + m[12] * m[1] * m[10] - m[12] * m[2] * m[9];
            inv[2] = m[1] * m[6] * m[15] - m[1] * m[7] * m[14] - m[5] * m[2] * m[15] + m[5] * m[3] * m[14] + m[13] * m[2] * m[7] - m[13] * m[3] * m[6];
            inv[6] = -m[0] * m[6] * m[15] + m[0] * m[7] * m[14] + m[4] * m[2] * m[15] - m[4] * m[3] * m[14] - m[12] * m[2] * m[7] + m[12] * m[3] * m[6];
            inv[10] = m[0] * m[5] * m[15] - m[0] * m[7] * m[13] - m[4] * m[1] * m[15] + m[4] * m[3] * m[13] + m[12] * m[1] * m[7] - m[12] * m[3] * m[5];
            inv[14] = -m[0] * m[5] * m[14] + m[0] * m[6] * m[13] + m[4] * m[1] * m[14] - m[4] * m[2] * m[13] - m[12] * m[1] * m[6] + m[12] * m[2] * m[5];
            inv[3] = -m[1] * m[6] * m[11] + m[1] * m[7] * m[10] + m[5] * m[2] * m[11] - m[5] * m[3] * m[10] - m[9] * m[2] * m[7] + m[9] * m[3] * m[6];
            inv[7] = m[0] * m[6] * m[11] - m[0] * m[7] * m[10] - m[4] * m[2] * m[11] + m[4] * m[3] * m[10] + m[8] * m[2] * m[7] - m[8] * m[3] * m[6];
            inv[11] = -m[0] * m[5] * m[11] + m[0] * m[7] * m[9] + m[4] * m[1] * m[11] - m[4] * m[3] * m[9] - m[8] * m[1] * m[7] + m[8] * m[3] * m[5];
            inv[15] = m[0] * m[5] * m[10] - m[0] * m[6] * m[9] - m[4] * m[1] * m[10] + m[4] * m[2] * m[9] + m[8] * m[1] * m[6] - m[8] * m[2] * m[5];
            double det = m[0] * inv[0] + m[1] * inv[4] + m[2] * inv[8] + m[3] * inv[12];
            if (Math.Abs(det) < 1e-20) return (double[])m.Clone();
            for (int i = 0; i < 16; i++) inv[i] /= det;
            return inv;
        }
    }
}
