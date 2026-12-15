using ICE.Utilities.Cosmic_Helper;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ICE.Ui.DebugWindowTabs
{
    internal class Ui_TaskManagerInfo
    {
        private static uint mission = 0;
        private static int frameDelay = 4;
        private static List<Vector3> pathTo = new List<Vector3>();
        private static Vector3 pathToArea = new Vector3();

        public static void Draw()
        {
            ImGui.Text($"Running task: {P.TaskManager.NumQueuedTasks != 0} | Amount of queue'd task: {P.TaskManager.NumQueuedTasks}");
            string currentTask = P.TaskManager.CurrentTask?.Name ?? "";
            ImGui.Text($"Current task running: {currentTask}");
            ImGui.Text($"Current State: {SchedulerMain.State}");
            ImGui.Text($"Task Count: {P.TaskManager.Tasks.Count}");
            if (ImGui.Button("Set State to Idle".Loc()))
            {
                SchedulerMain.EnterIdle(StopReasons.User);
            }

            if (ImGui.Button("Stop Task".Loc()))
            {
                P.TaskManager.Tasks.Clear();
                P.TaskManager.Abort();
            }

            ImGui.SetNextItemWidth(100);
            ImGui.InputUInt("Mission", ref mission);

            if (ImGui.Button("Path to mission".Loc()))
            {
                P.TaskManager.Enqueue(() => Task_FindMission.Navmesh_MoveToMission(mission), "Testing Moveto Task", Utils.TaskConfig);
            }
            ImGui.InputInt("Frame Delay", ref frameDelay);
            if (ImGui.Button("Running Mission Test".Loc()))
            {
                Task_FindMission.Enqueue();
            }
            if (ImGui.Button("Abandon Mission".Loc()))
            {
                Task_AbandonMission.Enqueue();
            }
            if (ImGui.Button("Path to repair NPC".Loc()))
            {
                P.TaskManager.Enqueue(() => Task_Repair.PathToRepair(), "Pathing to repair NPC");
            }
            if (ImGui.Button("Test Repair Function".Loc()))
            {
                Task_Repair.Enqueue();
            }
            ImGui.Text($"Current waypoint list count: {pathTo.Count}");

            ImGui.SetNextItemWidth(250);
            ImGui.InputFloat3("Destination", ref pathToArea);
            if (ImGui.Button("Set Area".Loc()))
            {
                pathToArea = ECommons.GameHelpers.Player.Position;
            }
            if (ImGui.Button("Create waypoint list".Loc()))
            {
                Vector3 currentPos = ECommons.GameHelpers.Player.Position;

                // Fire and forget - this will update pathTo when complete
                _ = Task.Run(async () =>
                {
                    pathTo = await FindTask(currentPos);
                });
            }
            if (ImGui.Button("Test Fishing Moveto".Loc()))
            {
                P.TaskManager.Enqueue(() => Task_FindMission.Navmesh_MoveToMission(mission), "Testing fishing moveto",configuration: Utils.TaskConfig);
            }
            if (ImGui.Button("Test Crafting".Loc()))
            {
                Task_Craft.Enqueue();
            }
            if (ImGui.Button("Test Gather Targeting".Loc()))
            {
                Task_Gather.Enqueue();
            }
            if (ImGui.Button("Buy Items from shop".Loc()))
            {
                ManualRun.Start("偵錯視窗：Buy Items from shop", Task_BuyCosmoItems.Enqueue);
            }
        }

        private static async Task<List<Vector3>> FindTask(Vector3 currentPos)
        {
            IceLogging.DestinationLogs.Log(pathToArea);
            return await P.Navmesh.Pathfind(currentPos, pathToArea, false);
        }
    }
}
