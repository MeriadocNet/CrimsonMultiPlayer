namespace CDSE.Core.Saves;
public sealed partial class SaveDocument {
 static readonly QuestCatalog Cat=QuestCatalog.Shared;
 static readonly uint[] BaseKeys=Cat.Chapters.Where(c=>c.InternalName!="StoryDLC").SelectMany(c=>c.Quests).ToArray();
 public static int Done(QuestJournalState j)=>BaseKeys.Count(k=>j.Quest(k)==QuestStatus.Completed);
 public bool CompleteStoryCopy(string output){
  var j=ReadQuestJournal();
  if(BaseKeys.Distinct().Count()!=40 || BaseKeys.Last()!=1000358 || BaseKeys.Any(k=>!Cat.Quests[k].IsMain || DlcContent.Shared.Quests.Contains(k))) throw new InvalidDataException("catalog");
  if(Done(j)==40)return false;
  ulong stamp=j.Quests.Values.Concat(j.Missions.Values).Select(r=>r.Completed??0).DefaultIfEmpty().Max();
  if(stamp==0 || stamp>=1UL<<63 || j.DamagedMissions.Any())throw new InvalidDataException("journal");
  var block=SaveRecords.Read(blob,Layout,"QuestSaveData");
  var changes=new Dictionary<uint,Dictionary<string,ScalarValue>>();
  foreach(var k in BaseKeys.Where(k=>j.Quest(k)!=QuestStatus.Completed)){
   if(j.Quest(k)==QuestStatus.Unknown)throw new InvalidDataException();
   changes[k]=new(){["_questKey"]=new("QuestKey",4,k),["_state"]=new("QuestStateType",1,5),["_completedTime"]=new("uint64",8,stamp)};
  }
  var regions=RecordLists.Regions(blob,Layout,[new ListEdit(block.Fields.Named("_questStateList"),"QuestStateData","_questKey",changes)]).ToList();
  var last=block.Fields.Named("_lastCompletedMainQuestKey");
  last.Scalar(blob,"QuestKey",4);
  regions.Add((last.StartOffset,last.EndOffset,_=>BitConverter.GetBytes(1000358u)));
  var candidate=RecordLists.RewriteRegions(blob,EditBuffer,regions);
  void Verify(QuestJournalState b){
    if(Done(b)!=40 || b.LastCompletedMainQuest!=1000358 || b.TraceMission!=j.TraceMission ||
       !b.Missions.OrderBy(x=>x.Key).SequenceEqual(j.Missions.OrderBy(x=>x.Key)) ||
       !b.Stages.OrderBy(x=>x.Key).SequenceEqual(j.Stages.OrderBy(x=>x.Key)) ||
       j.Quests.Keys.Union(b.Quests.Keys).Except(BaseKeys).Any(k=>j.Quests.GetValueOrDefault(k)!=b.Quests.GetValueOrDefault(k)))throw new InvalidDataException("unexpected journal changes");
  }
  Transact(candidate,["QuestSaveData"],(layout,_)=>Verify(QuestJournalState.Read(candidate,layout,SaveRecords.Read(candidate,layout,"QuestSaveData"))));
  SaveCopy(output);
  var check=Open(output);
  if(check.BlobSha256!=BlobSha256)throw new InvalidDataException("roundtrip");
  Verify(check.ReadQuestJournal());
  return true;
 }
}
