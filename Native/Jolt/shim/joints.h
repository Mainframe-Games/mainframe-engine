// Joints and pulls of mfjolt: Jolt constraints made of Jolt's own parts. Not public.
#pragma once

#include "world.h"

#include <Jolt/Physics/Constraints/ConstraintPart/AxisConstraintPart.h>
#include <Jolt/Physics/Constraints/ConstraintPart/DualAxisConstraintPart.h>
#include <Jolt/Physics/Constraints/ConstraintPart/HingeRotationConstraintPart.h>
#include <Jolt/Physics/Constraints/ConstraintPart/RotationEulerConstraintPart.h>
#include <Jolt/Physics/Constraints/ConstraintPart/SpringPart.h>
#include <Jolt/Physics/Constraints/TwoBodyConstraint.h>

namespace mfjolt
{
// What both have in common: two bodies and a frame in each. The frames are measured from the bodies' origins.
class Link : public TwoBodyConstraint
{
public:
	Link(Body &first, Body &second);

	EConstraintSubType GetSubType() const override { return EConstraintSubType::User1; }
	void NotifyShapeChanged(const BodyID &, Vec3Arg) override { } // the centre of mass is asked for in every step
	Ref<ConstraintSettings> GetConstraintSettings() const override;
	Mat44 GetConstraintToBody1Matrix() const override { return Mat44::sRotationTranslation(mFrame1, Arm1()); }
	Mat44 GetConstraintToBody2Matrix() const override { return Mat44::sRotationTranslation(mFrame2, Arm2()); }
#ifdef JPH_DEBUG_RENDERER
	void DrawConstraint(DebugRenderer *) const override { }
#endif

	// Impulses of the last step (N s and N m s).
	virtual mfjolt_joint_load GetLoad() const = 0;

protected:
	// From the centre of mass to the anchor, in the body.
	Vec3 Arm1() const { return mAnchor1 - mBody1->GetShape()->GetCenterOfMass(); }
	Vec3 Arm2() const { return mAnchor2 - mBody2->GetShape()->GetCenterOfMass(); }

	Vec3 mAnchor1 = Vec3::sZero();
	Vec3 mAnchor2 = Vec3::sZero();
	Quat mFrame1 = Quat::sIdentity();
	Quat mFrame2 = Quat::sIdentity();
};

// Holds two anchors together, all three axes at once. Jolt's PointConstraintPart, but: positions keep the masses, most of the
// cost, until the arms have turned, and leave alone what is in place already; and it tells a TurnPart what it holds.
class PinPart
{
public:
	void Prepare(const Body &first, const Body &second, Vec3Arg arm1, Vec3Arg arm2, bool holds);
	void Deactivate() { mOn = false; mTotal = Vec3::sZero(); }
	void WarmStart(Body &first, Body &second, float ratio);
	bool Solve(Body &first, Body &second);
	bool SolvePosition(Body &first, Body &second, float baumgarte);
	Vec3 GetTotalLambda() const { return mTotal; }
	void SaveState(StateRecorder &stream) const { stream.Write(mTotal); }
	void RestoreState(StateRecorder &stream) { stream.Read(mTotal); }

private:
	friend class TurnPart;

	void Weigh(const Body &first, const Body &second, Vec3Arg arm1, Vec3Arg arm2);
	bool Apply(Body &first, Body &second, Vec3Arg impulse) const;

	// When the anchors are held a body swings about its own, and counts with its inertia there.
	bool mOn = false;
	Vec3 mLocal1, mLocal2;      // from the centres of mass to the anchors, in the bodies
	Vec3 mArm1, mArm2;          // in the world
	Mat44 mInertia1, mInertia2; // inverse, in the world; 0 for a body that does not move
	float mInverse1 = 0.0f, mInverse2 = 0.0f;
	Mat44 mMass; // of the anchors
	Vec3 mTotal = Vec3::sZero();
};

// One row about an axis. Jolt's AngleConstraintPart counts only the inertia about the centres of mass; for a small body on a long arm that is a hundred
// times too little, and the solver's few iterations do not make up for it. This one counts the pin, and is exact when the pin is solved right after it.
class TurnPart
{
public:
	void Prepare(const PinPart &pin, Vec3Arg axis, float bias);
	void PrepareSpring(const PinPart &pin, Vec3Arg axis, float delta, float error, float frequency, float damping);
	void Deactivate() { mMass = mTotal = 0.0f; }
	bool IsActive() const { return mMass != 0.0f; }
	void WarmStart(Body &first, Body &second, float ratio);
	bool Solve(Body &first, Body &second, Vec3Arg axis, float least, float most);
	bool SolvePosition(Body &first, Body &second, float error, float baumgarte) const;
	float GetTotalLambda() const { return mTotal; }
	void SaveState(StateRecorder &stream) const { stream.Write(mTotal); }
	void RestoreState(StateRecorder &stream) { stream.Read(mTotal); }

private:
	float InverseMass(const PinPart &pin, Vec3Arg axis);
	bool Apply(Body &first, Body &second, float impulse) const;

	Vec3 mTurn1, mTurn2; // what an impulse of 1 does to each body
	float mMass = 0.0f;
	SpringPart mSpring;
	float mTotal = 0.0f;
};

class Joint final : public Link
{
public:
	JPH_OVERRIDE_NEW_DELETE

	Joint(Body &first, Body &second, const mfjolt_joint_desc &desc);

	void Set(const mfjolt_joint_axis *linear, const mfjolt_joint_axis *angular);
	mfjolt_joint_load GetLoad() const override;

	void ResetWarmStart() override;
	void SetupVelocityConstraint(float delta) override;
	void WarmStartVelocityConstraint(float ratio) override;
	bool SolveVelocityConstraint(float delta) override;
	bool SolvePositionConstraint(float delta, float baumgarte) override;
	void SaveState(StateRecorder &stream) const override;
	void RestoreState(StateRecorder &stream) override;

private:
	// How the locked axes are held: together when they make one of Jolt's parts, which converges better than a row for each.
	enum class Hold { Rows, All, Two };

	template <class Part>
	struct Row
	{
		Part mLimit, mMotor, mSpring;
		Vec3 mAxis = Vec3::sZero();
		float mMin = 0.0f, mMax = 0.0f; // impulses of the limit
		float mMotorMax = 0.0f;
	};

	// An angle, the unit axis about which it changes, and how fast it does for each radian per second about that axis.
	struct Angle
	{
		Vec3 mAxis;
		float mValue;
		float mRate;
	};

	struct Offset
	{
		Vec3 mArm1; // from body 1's centre of mass to where the row acts
		Vec3 mArm2;
		Vec3 mBetween;
	};

	Hold HoldOf(const mfjolt_joint_axis *axes, uint32 *two) const;
	Quat World1() const { return (mBody1->GetRotation() * mFrame1).Normalized(); }
	Quat World2() const { return (mBody2->GetRotation() * mFrame2).Normalized(); }
	void Measure(Angle *angles, uint32 which) const;
	Offset MeasureOffset(Vec3 *axes) const;
	uint32 LinearRows() const { return (mFlags & MFJOLT_JOINT_LENGTH) != 0 ? 1 : 3; }
	uint32 AngularRows() const { return (mFlags & MFJOLT_JOINT_CONE) != 0 ? 2 : 3; }
	template <class Part>
	bool SetLimit(Row<Part> &row, const mfjolt_joint_axis &axis, float value, float rate, bool angular, float delta, float reach, float &bias) const;
	bool SolveTurn(TurnPart &part, Vec3Arg axis, float least, float most);

	uint32 mFlags;
	mfjolt_joint_axis mLinear[3];
	mfjolt_joint_axis mAngular[3];
	Hold mLinearHold = Hold::Rows, mAngularHold = Hold::Rows;
	uint32 mTwo[2] = {}; // the locked linear axes of Hold::Two
	bool mHasLinearDrives = false, mHasAngularDrives = false;
	bool mNearLimit = false; // of an angle that is not held, in this step
	Vec3 mTurning = Vec3::sZero(); // rad/s, of body 2 against body 1 after the last step: velocities may not be read while a step is set up

	PinPart mPin;
	DualAxisConstraintPart mLine;
	RotationEulerConstraintPart mTurn;
	HingeRotationConstraintPart mHinge;
	Row<AxisConstraintPart> mLinearRows[3];
	Row<TurnPart> mAngularRows[3];
};

// Draws body 2 towards a pose in body 1's space, with springs that are only so strong.
class Pull final : public Link
{
public:
	JPH_OVERRIDE_NEW_DELETE

	Pull(Body &first, Body &second) : Link(first, second) { }

	void Set(const mfjolt_pull &pull);
	mfjolt_joint_load GetLoad() const override { return { mMove.mTotal.Length(), mTurn.mTotal.Length() }; }

	bool IsActive() const override { return (mTurn.mOn || mMove.mOn) && Link::IsActive(); }
	void ResetWarmStart() override;
	void SetupVelocityConstraint(float delta) override;
	void WarmStartVelocityConstraint(float ratio) override;
	bool SolveVelocityConstraint(float delta) override;
	bool SolvePositionConstraint(float, float) override { return false; }
	void SaveState(StateRecorder &stream) const override;
	void RestoreState(StateRecorder &stream) override;

private:
	struct Spring
	{
		bool mOn = false;
		float mFrequency = 0.0f, mDamping = 0.0f, mMax = 0.0f;
		float mMassScale = 0.0f;
		Mat44 mMass = Mat44::sZero(); // of the two bodies together, for three axes at once
		Vec3 mBias = Vec3::sZero();
		Vec3 mTotal = Vec3::sZero();

		void Prepare(float delta, Vec3Arg error);
		Vec3 Solve(Vec3Arg velocity, float delta);
	};

	void Turn(Vec3Arg impulse);
	void Move(Vec3Arg impulse);

	Quat mRotation = Quat::sIdentity();
	Vec3 mPosition = Vec3::sZero();
	Mat44 mInertia1 = Mat44::sZero(), mInertia2 = Mat44::sZero(); // inverse, in the world, for the coming velocity steps
	Spring mTurn, mMove;
};
} // namespace mfjolt
