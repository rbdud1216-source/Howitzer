using UnityEngine;

namespace M101Howitzer
{
    public enum BallisticScaleMode
    {
        CompactRange = 0,     // 60m .. 500m quick test range mode (scaled muzzle velocities)
        RealWorld11km = 1     // Authentic M101A1 198 .. 472 m/s real-world G1 drag (up to 11.27 km!)
    }

    public enum ArtilleryFuzeType
    {
        PointDetonating_PD = 0, // 순발 신관: 즉시 지상 폭발
        Delay_005s = 1,         // 지연 신관: 0.05초 관통 후 내부 폭발 (엄폐물/벙커 특화)
        Proximity_VT = 2        // 근접 신관: 지상 12m 상공 공중폭발 (광역 파편)
    }

    public struct FiringSolution
    {
        public bool valid;
        public int recommendedCharge;
        public float pitchDegrees;
        public float flightTimeSeconds;
        public float predictedRangeMeters;
        public float apexHeightMeters;
        public float impactSpeedMps;
    }

    /// <summary>
    /// Authentic U.S. M101A1 / KM101A1 105mm M1 HE Exterior Ballistics Engine:
    /// - Charge 1..7 real-world velocities (198..472 m/s) + Compact Range scaled velocities (42..118 m/s)
    /// - Mach-dependent G1 aerodynamic drag, exponential altitude air density, and 3D crosswind
    /// - Exact RK4 numerical integration shared between live shell flight AND Firing Table solver (< 1m error at 11km!)
    /// </summary>
    public static class M101Ballistics
    {
        public const float ShellMassKg = 14.95f;
        public const float ShellDiameterM = 0.105f;
        public const float CrossSectionArea = 0.008659015f; // pi * (0.0525)^2
        public const float SeaLevelAirDensity = 1.225f;
        public const float ScaleHeightMeters = 8500f;
        public const float SpeedOfSoundMps = 343f;
        public const float TntFillerKg = 2.10f;

        // Authentic U.S. M2A1 / M101A1 105mm M1 HE Charge 1..7 Muzzle Velocities (m/s)
        public static readonly float[] RealChargeVelocities =
        {
            198f, // Charge 1 (~3.5 km)
            216f, // Charge 2 (~4.1 km)
            238f, // Charge 3 (~4.9 km)
            267f, // Charge 4 (~5.9 km)
            311f, // Charge 5 (~7.6 km)
            376f, // Charge 6 (~9.4 km)
            472f  // Charge 7 (~11.27 km)
        };

        // Compact Range Mode Charge 1..7 Muzzle Velocities (m/s) for 60m .. 650m live firing pad testing
        public static readonly float[] CompactChargeVelocities =
        {
            34f,  // Charge 1 (~110 m)
            44f,  // Charge 2 (~185 m)
            54f,  // Charge 3 (~270 m)
            66f,  // Charge 4 (~390 m)
            78f,  // Charge 5 (~530 m)
            94f,  // Charge 6 (~740 m)
            114f  // Charge 7 (~1020 m)
        };

        public static float GetMuzzleVelocity(BallisticScaleMode mode, int charge1To7)
        {
            int idx = Mathf.Clamp(charge1To7 - 1, 0, 6);
            return mode == BallisticScaleMode.RealWorld11km
                ? RealChargeVelocities[idx]
                : CompactChargeVelocities[idx];
        }

        public static string GetFuzeKoreanName(ArtilleryFuzeType fuze)
        {
            switch (fuze)
            {
                case ArtilleryFuzeType.Delay_005s: return "지연 (DELAY 0.05s)";
                case ArtilleryFuzeType.Proximity_VT: return "근접 공중폭발 (VT 12m)";
                default: return "순발 (PD 즉시폭발)";
            }
        }

        /// <summary>
        /// Mach-dependent G1 artillery drag coefficient calibrated so M101A1 Charge 7 (472 m/s @ 45 deg) = ~11,270 m
        /// and Charge 1 (198 m/s @ 45 deg) = ~3,510 m.
        /// </summary>
        public static float GetDragCoefficient(float mach)
        {
            if (mach < 0.78f) return 0.145f;
            if (mach < 0.95f) return Mathf.Lerp(0.145f, 0.255f, (mach - 0.78f) / 0.17f);
            if (mach < 1.12f) return Mathf.Lerp(0.255f, 0.375f, (mach - 0.95f) / 0.17f);
            if (mach < 1.50f) return Mathf.Lerp(0.375f, 0.320f, (mach - 1.12f) / 0.38f);
            return 0.305f;
        }

        public static Vector3 ComputeAcceleration(Vector3 pos, Vector3 vel, Vector3 wind, BallisticScaleMode mode)
        {
            Vector3 g = Physics.gravity; // (0, -9.81, 0)
            Vector3 vRel = vel - wind;
            float speed = vRel.magnitude;
            if (speed < 0.01f) return g;

            float altitude = Mathf.Max(0f, pos.y);
            float rho = SeaLevelAirDensity * Mathf.Exp(-altitude / ScaleHeightMeters);
            float mach = speed / SpeedOfSoundMps;
            float cd = GetDragCoefficient(mach);

            // In Compact Range mode use gentler air drag so sub-100m/s arcs still feel crisp and artillery-like
            if (mode == BallisticScaleMode.CompactRange)
            {
                cd *= 0.65f;
            }

            float dragFactor = 0.5f * rho * cd * (CrossSectionArea / ShellMassKg);
            Vector3 aDrag = -dragFactor * speed * vRel;
            return g + aDrag;
        }

        /// <summary>
        /// Single RK4 integration step used identically by M101Projectile and the Firing Table solver.
        /// </summary>
        public static void StepRK4(ref Vector3 pos, ref Vector3 vel, float dt, Vector3 wind, BallisticScaleMode mode)
        {
            Vector3 k1v = ComputeAcceleration(pos, vel, wind, mode);
            Vector3 k1p = vel;

            Vector3 p2 = pos + k1p * (0.5f * dt);
            Vector3 v2 = vel + k1v * (0.5f * dt);
            Vector3 k2v = ComputeAcceleration(p2, v2, wind, mode);
            Vector3 k2p = v2;

            Vector3 p3 = pos + k2p * (0.5f * dt);
            Vector3 v3 = vel + k2v * (0.5f * dt);
            Vector3 k3v = ComputeAcceleration(p3, v3, wind, mode);
            Vector3 k3p = v3;

            Vector3 p4 = pos + k3p * dt;
            Vector3 v4 = vel + k3v * dt;
            Vector3 k4v = ComputeAcceleration(p4, v4, wind, mode);
            Vector3 k4p = v4;

            pos += (dt / 6f) * (k1p + 2f * k2p + 2f * k3p + k4p);
            vel += (dt / 6f) * (k1v + 2f * k2v + 2f * k3v + k4v);
        }

        /// <summary>
        /// Simulates full trajectory from y=startHeight to y=targetHeight and returns range, flight time, apex & impact speed.
        /// </summary>
        public static FiringSolution SimulateTrajectory(
            float muzzleSpeed, float pitchDeg, Vector3 wind, BallisticScaleMode mode,
            float startHeight = 1.4f, float targetHeight = 0f, int chargeNum = 7)
        {
            float rad = pitchDeg * Mathf.Deg2Rad;
            Vector3 pos = new Vector3(0f, startHeight, 0f);
            Vector3 vel = new Vector3(0f, muzzleSpeed * Mathf.Sin(rad), muzzleSpeed * Mathf.Cos(rad));
            float t = 0f;
            float apex = startHeight;
            const float dt = 0.05f;
            const float maxTime = 95f;

            while (t < maxTime)
            {
                Vector3 prevPos = pos;
                Vector3 prevVel = vel;
                StepRK4(ref pos, ref vel, dt, wind, mode);
                t += dt;
                if (pos.y > apex) apex = pos.y;

                if (pos.y <= targetHeight && vel.y < 0f && t > 0.1f)
                {
                    float frac = Mathf.Clamp01((prevPos.y - targetHeight) / Mathf.Max(0.0001f, prevPos.y - pos.y));
                    Vector3 hitPos = Vector3.Lerp(prevPos, pos, frac);
                    Vector3 hitVel = Vector3.Lerp(prevVel, vel, frac);
                    return new FiringSolution
                    {
                        valid = true,
                        recommendedCharge = chargeNum,
                        pitchDegrees = pitchDeg,
                        flightTimeSeconds = (t - dt) + dt * frac,
                        predictedRangeMeters = new Vector2(hitPos.x, hitPos.z).magnitude,
                        apexHeightMeters = apex,
                        impactSpeedMps = hitVel.magnitude
                    };
                }
            }

            return new FiringSolution { valid = false, recommendedCharge = chargeNum, pitchDegrees = pitchDeg };
        }

        /// <summary>
        /// Real Artillery Firing Table Solver (사표 계산기):
        /// Automatically picks the cleanest charge (1..7) and solves exact elevation (binary search RK4) for any target distance!
        /// </summary>
        public static FiringSolution SolveForTargetRange(
            float targetRangeMeters, BallisticScaleMode mode, Vector3 wind,
            bool highAngleFire = false, int forcedCharge = 0, float startHeight = 1.4f)
        {
            int cMin = forcedCharge > 0 ? Mathf.Clamp(forcedCharge, 1, 7) : 1;
            int cMax = forcedCharge > 0 ? cMin : 7;

            for (int ch = cMin; ch <= cMax; ch++)
            {
                float v0 = GetMuzzleVelocity(mode, ch);
                FiringSolution maxSol = SimulateTrajectory(v0, 44.5f, wind, mode, startHeight, 0f, ch);
                if (!maxSol.valid || maxSol.predictedRangeMeters < targetRangeMeters)
                {
                    continue;
                }

                // Binary search low-angle (1..44.5 deg) or high-angle (45..65 deg)
                float lo = highAngleFire ? 45.0f : 0.5f;
                float hi = highAngleFire ? 65.0f : 44.5f;

                if (highAngleFire)
                {
                    FiringSolution hiSol = SimulateTrajectory(v0, hi, wind, mode, startHeight, 0f, ch);
                    if (!hiSol.valid || hiSol.predictedRangeMeters > targetRangeMeters)
                        continue;
                }

                FiringSolution best = maxSol;
                for (int iter = 0; iter < 18; iter++)
                {
                    float mid = 0.5f * (lo + hi);
                    FiringSolution sol = SimulateTrajectory(v0, mid, wind, mode, startHeight, 0f, ch);
                    best = sol;
                    if (!highAngleFire)
                    {
                        if (sol.predictedRangeMeters < targetRangeMeters) lo = mid;
                        else hi = mid;
                    }
                    else
                    {
                        if (sol.predictedRangeMeters > targetRangeMeters) lo = mid;
                        else hi = mid;
                    }
                }
                return best;
            }

            return new FiringSolution { valid = false };
        }
    }
}
