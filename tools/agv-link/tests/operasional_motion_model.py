"""Fixture offline untuk encoder kuadratur, PI roda dan odometri acuan Unity."""
import math
import unittest


# Nilai nominal dari AGVKinematics.cs dan EncoderModel.cs, untuk fixture saja.
WHEEL_DIAMETER_M = 0.060
WHEEL_TRACK_M = 0.216
ENCODER_CPR = 5880
AB_SEQUENCE = (0, 1, 3, 2)


class QuadratureFixture:
    def __init__(self):
        self.phase = 0
        self.ticks = 0
        self.invalid = 0

    def update(self, a, b):
        phase = (int(a) << 1) | int(b)
        step = (AB_SEQUENCE.index(phase) - AB_SEQUENCE.index(self.phase)) % 4
        self.phase = phase
        if step == 1:
            self.ticks += 1
        elif step == 3:
            self.ticks -= 1
        elif step == 2:
            self.invalid += 1


def odometry_step(pose, delta_left, delta_right, dt_s):
    """Konvensi internal Unity: yaw positif ke kanan, nol menghadap +Z."""
    if not math.isfinite(dt_s) or dt_s <= 0:
        raise ValueError("Interval encoder tidak valid")
    x, z, yaw = pose
    metres_per_tick = math.pi * WHEEL_DIAMETER_M / ENCODER_CPR
    left_m = delta_left * metres_per_tick
    right_m = delta_right * metres_per_tick
    distance = (left_m + right_m) / 2
    yaw += (left_m - right_m) / WHEEL_TRACK_M
    return (x + distance * math.sin(yaw), z + distance * math.cos(yaw), yaw), (
        left_m / dt_s, right_m / dt_s,
    )


class WheelPiFixture:
    """Gains fixture, saturasi output dan integrasi kondisional."""
    def __init__(self, kp, ki):
        self.kp = kp
        self.ki = ki
        self.integral = 0.0

    def duty(self, target, measured, dt_s):
        if not all(math.isfinite(v) for v in (target, measured, dt_s)) or dt_s <= 0:
            self.integral = 0.0
            return 0.0
        error = target - measured
        proportional = self.kp * error
        candidate = self.integral + self.ki * error * dt_s
        proposed = proportional + candidate
        if -1 <= proposed <= 1 or (proposed > 1 and error < 0) or (proposed < -1 and error > 0):
            self.integral = candidate
        return max(-1.0, min(1.0, proportional + self.integral))


class MotionModelTests(unittest.TestCase):
    def test_signed_edges_and_invalid_transition(self):
        encoder = QuadratureFixture()
        for level in (1, 3, 2, 0):
            encoder.update(level >> 1, level & 1)
        self.assertEqual(encoder.ticks, 4)
        for level in (2, 3, 1, 0):
            encoder.update(level >> 1, level & 1)
        self.assertEqual(encoder.ticks, 0)
        encoder.update(1, 1)
        encoder.update(1, 1)
        self.assertEqual((encoder.ticks, encoder.invalid), (0, 1))

    def test_velocity_advance_and_reverse_in_unity_layout(self):
        pose, velocities = odometry_step((0, 0, 0), ENCODER_CPR, ENCODER_CPR, 2)
        self.assertAlmostEqual(pose[1], math.pi * WHEEL_DIAMETER_M)
        self.assertAlmostEqual(velocities[0], velocities[1])
        self.assertAlmostEqual(velocities[0], pose[1] / 2)
        pose, _ = odometry_step(pose, -ENCODER_CPR, -ENCODER_CPR, 2)
        self.assertAlmostEqual(pose[1], 0)

    def test_node_turn_90_degrees_without_translation(self):
        ticks = round(math.pi / 2 * WHEEL_TRACK_M / 2 / (math.pi * WHEEL_DIAMETER_M) * ENCODER_CPR)
        pose, (left_speed, right_speed) = odometry_step((0, 0, 0), ticks, -ticks, math.pi)
        self.assertAlmostEqual(pose[2], math.pi / 2, places=3)
        self.assertEqual(pose[:2], (0, 0))
        self.assertAlmostEqual(left_speed, -right_speed)

    def test_pi_recovers_without_windup_when_wheel_stalls(self):
        loop = WheelPiFixture(kp=5, ki=1)
        for _ in range(100):
            self.assertEqual(loop.duty(0.4, 0.0, 0.020), 1.0)
        self.assertEqual(loop.integral, 0)
        self.assertEqual(loop.duty(0.0, 0.0, 0.020), 0.0)
        self.assertLess(loop.duty(-0.10, 0.0, 0.020), 0)
        self.assertEqual(loop.duty(float("nan"), 0.0, 0.020), 0.0)
        self.assertEqual(loop.integral, 0)


if __name__ == "__main__":
    unittest.main(verbosity=2)
