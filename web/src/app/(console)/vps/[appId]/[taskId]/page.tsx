import { VpsDetail } from "@/features/vps/vps-detail";

const safeDecode = (s: string) => {
  try {
    return decodeURIComponent(s);
  } catch {
    return s;
  }
};

export default async function VpsPage({
  params,
}: {
  params: Promise<{ appId: string; taskId: string }>;
}) {
  const p = await params;
  return <VpsDetail appId={safeDecode(p.appId)} taskId={safeDecode(p.taskId)} />;
}