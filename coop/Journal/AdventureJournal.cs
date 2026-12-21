namespace CDSE.Core.Saves;

public sealed partial class SaveDocument
{
    // The adventure catalogue is deliberately narrower than QuestSaveData: the
    // game also keeps vendors, repeatable map triggers and challenges there.
    private static readonly QuestCatalog Journal = QuestCatalog.Shared;
    private static readonly HashSet<uint> JournalMissions = Journal.Quests.Keys.SelectMany(Journal.Tree).ToHashSet();
    private static bool Finished(QuestJournalState j) =>
        Journal.Quests.Keys.All(k => j.Quest(k) == QuestStatus.Completed) &&
        JournalMissions.All(k => j.Mission(k) == QuestStatus.Completed);
    private static HashSet<uint> FinishStages(QuestJournalState j) =>
        j.Stages.Keys.Where(k => j.Stage(k) != QuestStatus.Completed &&
            !j.ConnectedStages.Contains(k) && (!Journal.SharedStages.TryGetValue(k,out var owners) ||
                owners.All(m => JournalMissions.Contains(m) || j.Mission(m) == QuestStatus.NotStarted))).ToHashSet();

    public bool AdventureComplete()
    {
        var j=ReadQuestJournal();
        if (j.DamagedMissions.Count>0) throw new InvalidDataException("Damaged mission rows.");
        return Finished(j) && FinishStages(j).Count==0;
    }

    public bool CompleteAdventureCopy(string output)
    {
        DlcContent.Refuse(true);
        if (File.Exists(output)) throw new IOException("Output must be new.");
        if (Journal.Quests.Count != 296 || Journal.Quests.Values.Count(q=>q.IsMain) != 43 ||
            JournalMissions.Count != 4068 || !JournalMissions.SetEquals(Journal.Missions.Keys) ||
            Journal.Chapters.Single(c=>c.InternalName=="StoryDLC").Quests.Length != 3)
            throw new InvalidDataException("Unexpected adventure catalog.");
        var before = ReadQuestJournal();
        if (before.DamagedMissions.Count != 0 || Journal.Quests.Keys.Any(k=>before.Quest(k)==QuestStatus.Unknown)
            || JournalMissions.Any(k=>before.Mission(k)==QuestStatus.Unknown)
            || before.Stages.Keys.Any(k=>before.Stage(k)==QuestStatus.Unknown))
            throw new InvalidDataException("Unsafe journal row.");
        var stages = FinishStages(before);
        if (Finished(before) && stages.Count==0) return false;
        ulong stamp = before.Quests.Values.Concat(before.Missions.Values)
            .SelectMany(v=>new[]{v.Completed??0, v.Branched??0}).DefaultIfEmpty().Max();
        if(stamp==0 || stamp>=1UL<<63) throw new InvalidDataException("Invalid quest time.");
        var block = SaveRecords.Read(blob,Layout,"QuestSaveData");
        var q = new Dictionary<uint,Dictionary<string,ScalarValue>>();
        foreach(var key in Journal.Quests.Keys.Where(k=>before.Quest(k)!=QuestStatus.Completed))
            q.Add(key,new() {
                ["_questKey"]=new("QuestKey",4,key), ["_state"]=new("QuestStateType",1,5),
                ["_completedTime"]=new("uint64",8,stamp)
            });
        var tags=ReadUsedTags();
        var m = new Dictionary<uint,Dictionary<string,ScalarValue>>();
        foreach(var key in JournalMissions.Where(k=>before.Mission(k)!=QuestStatus.Completed))
            m.Add(key,QuestRecovery.ClosedMission(key,tags.GetValueOrDefault(key),stamp));
        var edits = new List<ListEdit>();
        if(q.Count>0)edits.Add(new(block.Fields.Named("_questStateList"),"QuestStateData","_questKey",q));
        if(m.Count>0)edits.Add(new(block.Fields.Named("_missionStateList"),"MissionStateData","_key",m));
        var regions=RecordLists.Regions(blob,Layout,edits).ToList();
        var stageList=block.Fields.Named("_stageStateData");
        int stageRows=stageList.ListElements.Length;
        if (stages.Count>0)
        {
            var plan=new CheckpointPlan(CheckpointAction.Skip,0,0,[],[],[],[],[],[..stages],[],[],[],false);
            regions.AddRange(QuestRecovery.StageRegions(blob,Layout,stageList,plan,stamp));
        }
        var candidate=RecordLists.RewriteRegions(blob,EditBuffer,regions);
        static bool Unchanged(IReadOnlyDictionary<uint,JournalRecord> a,IReadOnlyDictionary<uint,JournalRecord> b,IEnumerable<uint> updated) =>
            a.Keys.Union(b.Keys).Except(updated).All(k=>a.GetValueOrDefault(k)==b.GetValueOrDefault(k));
        void Verify(QuestJournalState after) {
            if(!Finished(after) || FinishStages(after).Count!=0 || after.DamagedMissions.Count>0 ||
               before.LastCompletedMainQuest!=after.LastCompletedMainQuest || before.TraceMission!=after.TraceMission ||
               !before.ConnectedStages.SetEquals(after.ConnectedStages) ||
               !Unchanged(before.Quests,after.Quests,q.Keys) || !Unchanged(before.Missions,after.Missions,m.Keys) ||
               !Unchanged(before.Stages,after.Stages,stages) ||
               q.Keys.Any(k=>after.Quests[k].Completed!=stamp) || m.Keys.Any(k=>after.Missions[k].Completed!=stamp) ||
               stages.Any(k=>after.Stage(k)!=QuestStatus.Completed || after.Stages[k].Completed!=stamp))
               throw new InvalidDataException("Unexpected change outside the adventure journal.");
        }
        Transact(candidate,["QuestSaveData"],(layout,_)=>{
            var next=SaveRecords.Read(candidate,layout,"QuestSaveData");
            if(next.Fields.Named("_stageStateData").ListElements.Length!=stageRows)throw new InvalidDataException("Stage count");
            Verify(QuestJournalState.Read(candidate,layout,next));
        });
        SaveCopy(output);
        var reread=Open(output);
        if(reread.BlobSha256!=BlobSha256)throw new InvalidDataException("Reopen failed");
        Verify(reread.ReadQuestJournal());
        return true;
    }
}
