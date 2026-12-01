// TODO(API-A): giữ đồng bộ với VpuSimulator.Domain.Enums.AiFlowCode (BE chỉ trả mã số).
const NAMES: Record<number, string> = {
  0: "VehicleRecognition",
  2: "HumanRecognition",
  4: "DrivingAgainstTraffic",
  5: "RunningRedLight",
  6: "IllegalParking",
  7: "Speeding",
  8: "LaneChangeViolation",
  9: "DrivingWrongLane",
  10: "EnteringProhibitedArea",
  11: "ViolationOfLaneMarkings",
  14: "TrespassingRestrictedAreas",
  16: "LaneIntrusionAndObstacleDetection",
  20: "CrossingVirtualFence",
  21: "AbnormalStop",
  23: "BasicTrafficDensity",
  26: "FireSmokeDetection",
  33: "AdvancedTrafficDensity",
  35: "AbnormalActivity",
  36: "CrossingSolidLine",
  37: "StoppingOnYellowBoxJunction",
  38: "IllegalRacingDangerousZigzagDriving",
};

export function aiFlowName(code: number | null | undefined): string {
  if (code === null || code === undefined) return "—";
  return NAMES[code] ?? `Code ${code}`;
}