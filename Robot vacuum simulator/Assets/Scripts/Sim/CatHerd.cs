using System.Collections.Generic;
using UnityEngine;

namespace RobotVacuum.Sim
{
    /// <summary>
    /// Steps a level's placed cats in a fixed order, once per physics step. The cats share the run's random
    /// stream, so stepping them in the same order every run is what keeps a seed's cats the same.
    /// The herd steps after the robot (order 0) has put this step's drive command on its body: the cats read the
    /// robot's velocity, and with both at the same order Unity doesn't promise which goes first.
    /// </summary>
    [DefaultExecutionOrder(ExecutionOrder)]
    public sealed class CatHerd : MonoBehaviour
    {
        /// <summary>After the robot (0), before the run recorder (1000).</summary>
        public const int ExecutionOrder = 10;

        readonly List<MovingCat> cats = new List<MovingCat>();

        public IReadOnlyList<MovingCat> Cats => cats;

        public void Add(MovingCat cat) => cats.Add(cat);

        void FixedUpdate()
        {
            float dt = Time.fixedDeltaTime;
            foreach (var cat in cats)
                if (cat != null) cat.Step(dt);
        }
    }
}
