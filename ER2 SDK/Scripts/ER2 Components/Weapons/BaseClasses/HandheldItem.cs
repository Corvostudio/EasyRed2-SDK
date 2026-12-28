using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

public partial class HandheldItem : ItemObject
{
    [Tooltip("IK target of the left hand on the item (the fore grip of a weapon).")]
    public Transform leftHandHoldPosition;
    [Tooltip("Third-person settings: animator controller, left hand IK and placement in the hands and on the back.")]
    public HandHeldAnims tpsAnims = new HandHeldAnims();


    [System.Serializable]
    public partial class HandHeldAnims
    {
        [Tooltip("Third-person animator controller used while holding this item (e.g. CCV2_rifle).")]
        public string userController = "CCV2_rifle";
        [Tooltip("Keep the left hand on its IK target while sprinting.")]
        public bool IKWhenSprinting = true;
        [Tooltip("How the right hand grips this item in third person. It takes the place of the grip used by the animations, so items with different grips can share a controller. From Animation = keep the grip of the animations.")]
        public RightHandGrip rightHandGrip = RightHandGrip.FromAnimation;
        [Tooltip("How the left hand grips this item in third person while it rests on Left Hand Hold Position. It takes the place of the grip used by the animations. From Animation = keep the grip of the animations.")]
        public LeftHandGrip leftHandGrip = LeftHandGrip.FromAnimation;
        [Tooltip("Offset of the item in the right hand. For small adjustments only.")]
        public Vector3 localPosInHands = Vector3.zero;

        [Tooltip("Scale of the item in the hands. 1 = unchanged.")]
        public float localScaleInHands = 1;//rescale in case of wrong scale
        [Tooltip("Offset of the item when stowed on the back or in the holster.")]
        public Vector3 localPosOnBack = Vector3.zero;
        [Tooltip("Rotation (euler angles) of the item when stowed on the back or in the holster.")]
        public Vector3 localRotOnBack = Vector3.zero;
    }
}

// Grips of the hands of the third-person soldier, named like the blend shapes of the hands.
// Saved by number and read by position in the game (ItemHandGrips): add new ones at the end.
public enum RightHandGrip { FromAnimation, HoldingRifle, HoldingPistol }
public enum LeftHandGrip { FromAnimation, HorizontalGrip, VerticalGrip }