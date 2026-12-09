namespace FoundriesFrontiers
{
    public partial class VillageRegistry
    {
        /// <summary>
        /// Once a day: bring every loaded villager's wound up to date, so the pace a wound
        /// takes off comes back as it heals even for someone nobody hits or tends.
        /// </summary>
        private void HealWounds(Village v)
        {
            if (v == null || !FFConfig.Current.Wounds.Enabled) return;
            int hurt = 0;
            foreach (FFVillager m in LoadedMembers(v.Id))
            {
                if (m == null || !m.Alive) continue;
                m.HealWoundSoFar();
                if (m.Wound > 0) hurt++;
            }
            v.WoundedToday = hurt;
        }
    }
}
