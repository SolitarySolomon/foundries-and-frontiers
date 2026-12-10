using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace FoundriesFrontiers
{
    /// <summary>
    /// One of a caravan's people. While the caravan is out of everyone's sight they exist
    /// only as this record: Snapshot is the entity as the game saves it (name, looks, health,
    /// personality, tool), and they are put back from it when someone comes near.
    /// </summary>
    public class CaravanMember
    {
        /// <summary>Their entity id the last time they were in the world. Changes each time they are put back.</summary>
        [JsonProperty] public long EntityId;
        [JsonProperty] public string Name = "";
        [JsonProperty] public bool Guard;
        [JsonProperty] public EnumTrade Trade;

        /// <summary>The entity's own saved form and its type code, taken at departure and kept fresh while they walk.</summary>
        [JsonProperty] public string Code;
        [JsonProperty] public byte[] Snapshot;

        /// <summary>What this one carries, by pool. Only traders carry.</summary>
        [JsonProperty] public Dictionary<EnumVillageResource, float> Goods = new Dictionary<EnumVillageResource, float>();

        public float Carrying(EnumVillageResource r) => Goods != null && Goods.TryGetValue(r, out float a) ? a : 0f;

        public void Add(EnumVillageResource r, float amount)
        {
            if (!float.IsFinite(amount) || amount == 0) return;
            Goods ??= new Dictionary<EnumVillageResource, float>();
            float now = Carrying(r) + amount;
            if (now <= 0.001f) Goods.Remove(r); else Goods[r] = now;
        }
    }

    /// <summary>
    /// A village's trading trip to another (BUILD_ORDER E19). The buyer sends it, carrying
    /// the payment out and the goods home. The route is a straight line between the two
    /// centres; Progress is blocks along the current leg.
    /// </summary>
    public class Caravan
    {
        [JsonProperty] public long Id;
        [JsonProperty] public long HomeId;
        [JsonProperty] public long PartnerId;

        [JsonProperty] public int HomeX, HomeZ, PartnerX, PartnerZ;

        /// <summary>0 going out, 1 coming home.</summary>
        [JsonProperty] public int Leg;
        [JsonProperty] public double Progress;

        /// <summary>The deal struck at departure: BuyAmount of BuyPool for PayAmount of PayPool.</summary>
        [JsonProperty] public EnumVillageResource BuyPool;
        [JsonProperty] public float BuyAmount;
        [JsonProperty] public EnumVillageResource PayPool;
        [JsonProperty] public float PayAmount;

        /// <summary>True while nobody is near: the members are records only and the clock moves them.</summary>
        [JsonProperty] public bool Abstract;

        /// <summary>Home reached out of sight, waiting for the village to be loaded to put them back.</summary>
        [JsonProperty] public bool WaitingHome;

        /// <summary>Blocks a second this caravan has really walked while watched, 0 until measured.</summary>
        [JsonProperty] public float MeasuredSpeed;

        [JsonProperty] public double DepartedDay;
        [JsonProperty] public List<CaravanMember> Members = new List<CaravanMember>();

        // Runtime only.
        [JsonIgnore] public float MissingFor;
        [JsonIgnore] public float SampleDist, SampleSec;
        [JsonIgnore] public float SnapshotIn;
        [JsonIgnore] public double BestProgress = -1;
        [JsonIgnore] public float StuckFor;
        [JsonIgnore] public double RetryAt;

        [JsonIgnore]
        public double Length
        {
            get
            {
                double dx = PartnerX - HomeX, dz = PartnerZ - HomeZ;
                return Math.Sqrt(dx * dx + dz * dz);
            }
        }

        /// <summary>The point at a distance along the current leg.</summary>
        public void PointAt(double along, out double x, out double z)
        {
            double len = Math.Max(1e-6, Length);
            double t = Math.Clamp(along / len, 0, 1);
            double fx = Leg == 0 ? HomeX : PartnerX, fz = Leg == 0 ? HomeZ : PartnerZ;
            double tx = Leg == 0 ? PartnerX : HomeX, tz = Leg == 0 ? PartnerZ : HomeZ;
            x = fx + (tx - fx) * t + 0.5;
            z = fz + (tz - fz) * t + 0.5;
        }

        /// <summary>How far along the current leg a position is, by projection onto it.</summary>
        public double Project(double x, double z)
        {
            double fx = Leg == 0 ? HomeX : PartnerX, fz = Leg == 0 ? HomeZ : PartnerZ;
            double tx = Leg == 0 ? PartnerX : HomeX, tz = Leg == 0 ? PartnerZ : HomeZ;
            double dx = tx - fx, dz = tz - fz;
            double len2 = dx * dx + dz * dz;
            if (len2 < 1e-6) return 0;
            double t = ((x - 0.5 - fx) * dx + (z - 0.5 - fz) * dz) / len2;
            return Math.Clamp(t, 0, 1) * Math.Sqrt(len2);
        }

        public float Carrying(EnumVillageResource r)
        {
            float sum = 0;
            foreach (CaravanMember m in Members) sum += m.Carrying(r);
            return sum;
        }

        public CaravanMember MemberById(long entityId)
        {
            foreach (CaravanMember m in Members) if (m.EntityId == entityId) return m;
            return null;
        }

        /// <summary>Route key, the same either way round.</summary>
        public static string RouteKey(long a, long b) => Math.Min(a, b) + "-" + Math.Max(a, b);
    }
}
