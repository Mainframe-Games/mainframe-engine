namespace MainframeEngine;

/// <summary>What joins the body of a <see cref="Ecs.RagdollBone"/> to that of the nearest bone above that has one.</summary>
public enum PhysicalBoneJointType
{
    /// <summary>Not joined: the body moves on its own when simulated.</summary>
    None,

    /// <summary>A ball joint.</summary>
    Pin,

    /// <summary>A swing cone and twist range about the joint's X: shoulders, hips, spines.</summary>
    ConeTwist,

    /// <summary>A hinge about the joint's Z with angle limits: knees, elbows.</summary>
    Hinge,

    /// <summary>A slider along the joint's X with distance limits.</summary>
    Slider,
}
