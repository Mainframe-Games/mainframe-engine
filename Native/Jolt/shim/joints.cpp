// Joints and pulls: see joints.h.
#include "joints.h"

#include <Jolt/Physics/Body/BodyLockInterface.h>
#include <Jolt/Physics/StateRecorder.h>

namespace mfjolt
{
namespace
{
class LinkSettings final : public TwoBodyConstraintSettings
{
public:
	TwoBodyConstraint *Create(Body &, Body &) const override { return nullptr; } // Jolt's own files of constraints are not used
};

float Wrap(float angle)
{
	if (angle > JPH_PI)
		return angle - 2.0f * JPH_PI;
	return angle < -JPH_PI ? angle + 2.0f * JPH_PI : angle;
}

Vec3 AxisOf(QuatArg rotation, uint32 axis) { return axis == 0 ? rotation.RotateAxisX() : axis == 1 ? rotation.RotateAxisY() : rotation.RotateAxisZ(); }

Mat44 InverseInertia(const Body &body) { return body.IsDynamic() ? body.GetMotionProperties()->GetInverseInertiaForRotation(Mat44::sRotation(body.GetRotation())) : Mat44::sZero(); }

// A joint's spring gets no more than a quarter of the step rate, above which it could not swing.
float Frequency(float frequency, float delta) { return min(frequency, 0.25f / delta); }

constexpr float cInPlace = 5.0e-4f;      // m: a pin with less between its anchors needs no correction
constexpr float cSameArm = 0.01f;         // of its length
constexpr float cInPlaceAngle = 1.0e-3f; // rad
constexpr float cSuddenTurn = 10.0f;     // rad/s: how much faster than in the last step a body may turn

uint32 Mode(const mfjolt_joint_axis &axis) { return axis.flags & MFJOLT_AXIS_LOCKED; }
bool IsLocked(const mfjolt_joint_axis &axis) { return Mode(axis) == MFJOLT_AXIS_LOCKED; }
bool HasMotor(const mfjolt_joint_axis &axis) { return (axis.flags & MFJOLT_AXIS_MOTOR) != 0; }
bool HasSpring(const mfjolt_joint_axis &axis) { return (axis.flags & MFJOLT_AXIS_SPRING) != 0 && axis.spring_frequency > 0.0f; }

// How far `value` is past what the axis allows; 0 inside.
float Past(const mfjolt_joint_axis &axis, float value, bool angular)
{
	if (Mode(axis) == MFJOLT_AXIS_FREE)
		return 0.0f;
	if (IsLocked(axis))
		return angular ? Wrap(value) : value;
	if (value - axis.lower <= axis.upper - value)
	{
		const float past = angular ? Wrap(value - axis.lower) : value - axis.lower;
		return axis.lower >= axis.upper ? past : min(past, 0.0f);
	}

	const float past = angular ? Wrap(value - axis.upper) : value - axis.upper;
	return axis.lower >= axis.upper ? past : max(past, 0.0f);
}
} // namespace

// ── Link ────────────────────────────────────────────────────────────────────

Link::Link(Body &first, Body &second) : TwoBodyConstraint(first, second, LinkSettings())
{
	SetNumPositionStepsOverride(10); // for the bodies joined, in place of 2: a swinging chain pulls out of joint by centimetres otherwise
}

Ref<ConstraintSettings> Link::GetConstraintSettings() const
{
	return new LinkSettings();
}

// ── PinPart ─────────────────────────────────────────────────────────────────

void PinPart::Prepare(const Body &first, const Body &second, Vec3Arg arm1, Vec3Arg arm2, bool holds)
{
	if (!holds)
	{
		mInertia1 = InverseInertia(first);
		mInertia2 = InverseInertia(second);
		Deactivate();
		return;
	}

	mLocal1 = arm1;
	mLocal2 = arm2;
	mInverse1 = first.IsDynamic() ? first.GetMotionProperties()->GetInverseMass() : 0.0f;
	mInverse2 = second.IsDynamic() ? second.GetMotionProperties()->GetInverseMass() : 0.0f;
	Weigh(first, second, first.GetRotation() * arm1, second.GetRotation() * arm2);
	if (!mOn)
		mTotal = Vec3::sZero();
}

void PinPart::Weigh(const Body &first, const Body &second, Vec3Arg arm1, Vec3Arg arm2)
{
	mInertia1 = InverseInertia(first);
	mInertia2 = InverseInertia(second);
	mArm1 = arm1;
	mArm2 = arm2;
	const Mat44 cross1 = Mat44::sCrossProduct(arm1), cross2 = Mat44::sCrossProduct(arm2);
	const Mat44 inverse = Mat44::sScale(mInverse1 + mInverse2) + cross1.Multiply3x3(mInertia1).Multiply3x3RightTransposed(cross1) +
		cross2.Multiply3x3(mInertia2).Multiply3x3RightTransposed(cross2);
	mOn = mMass.SetInversed3x3(inverse);
}

bool PinPart::Apply(Body &first, Body &second, Vec3Arg impulse) const
{
	if (first.IsDynamic())
	{
		first.GetMotionProperties()->SubLinearVelocityStep(mInverse1 * impulse);
		first.GetMotionProperties()->SubAngularVelocityStep(mInertia1.Multiply3x3(mArm1.Cross(impulse)));
	}

	if (second.IsDynamic())
	{
		second.GetMotionProperties()->AddLinearVelocityStep(mInverse2 * impulse);
		second.GetMotionProperties()->AddAngularVelocityStep(mInertia2.Multiply3x3(mArm2.Cross(impulse)));
	}

	return impulse != Vec3::sZero();
}

void PinPart::WarmStart(Body &first, Body &second, float ratio)
{
	if (!mOn)
		return;
	mTotal *= ratio;
	Apply(first, second, mTotal);
}

bool PinPart::Solve(Body &first, Body &second)
{
	if (!mOn)
		return false;
	const Vec3 impulse = mMass.Multiply3x3(first.GetLinearVelocity() + first.GetAngularVelocity().Cross(mArm1) - second.GetLinearVelocity() -
		second.GetAngularVelocity().Cross(mArm2));
	mTotal += impulse;
	return Apply(first, second, impulse);
}

bool PinPart::SolvePosition(Body &first, Body &second, float baumgarte)
{
	const Vec3 arm1 = first.GetRotation() * mLocal1, arm2 = second.GetRotation() * mLocal2;
	const Vec3 between = Vec3(second.GetCenterOfMassPosition() - first.GetCenterOfMassPosition()) + arm2 - arm1;
	if (!mOn || between.LengthSq() < Square(cInPlace))
		return false;
	// Along its arm a small body weighs many times what it does across: turned arms need new masses.
	if ((arm1 - mArm1).LengthSq() + (arm2 - mArm2).LengthSq() > Square(cSameArm) * (arm1.LengthSq() + arm2.LengthSq()))
		Weigh(first, second, arm1, arm2);
	const Vec3 impulse = -baumgarte * mMass.Multiply3x3(between);
	if (first.IsDynamic())
	{
		first.SubPositionStep(mInverse1 * impulse);
		first.SubRotationStep(mInertia1.Multiply3x3(arm1.Cross(impulse)));
	}

	if (second.IsDynamic())
	{
		second.AddPositionStep(mInverse2 * impulse);
		second.AddRotationStep(mInertia2.Multiply3x3(arm2.Cross(impulse)));
	}

	return true;
}

// ── TurnPart ────────────────────────────────────────────────────────────────

float TurnPart::InverseMass(const PinPart &pin, Vec3Arg axis)
{
	mTurn1 = pin.mInertia1.Multiply3x3(axis);
	mTurn2 = pin.mInertia2.Multiply3x3(axis);
	float inverse = axis.Dot(mTurn1 + mTurn2);
	if (pin.mOn)
	{
		const Vec3 slip = mTurn1.Cross(pin.mArm1) + mTurn2.Cross(pin.mArm2); // of the anchors, which the pin takes back
		inverse -= slip.Dot(pin.mMass.Multiply3x3(slip));
	}

	return inverse;
}

void TurnPart::Prepare(const PinPart &pin, Vec3Arg axis, float bias)
{
	const float inverse = InverseMass(pin, axis);
	if (!(inverse > FLT_MIN))
	{
		Deactivate();
		return;
	}

	mMass = 1.0f / inverse;
	mSpring.CalculateSpringPropertiesWithBias(bias);
}

void TurnPart::PrepareSpring(const PinPart &pin, Vec3Arg axis, float delta, float error, float frequency, float damping)
{
	const float inverse = InverseMass(pin, axis);
	if (inverse > FLT_MIN)
		mSpring.CalculateSpringPropertiesWithFrequencyAndDamping(delta, inverse, 0.0f, error, frequency, damping, mMass);
	else
		Deactivate();
}

bool TurnPart::Apply(Body &first, Body &second, float impulse) const
{
	if (impulse == 0.0f)
		return false;
	if (first.IsDynamic())
		first.GetMotionProperties()->SubAngularVelocityStep(impulse * mTurn1);
	if (second.IsDynamic())
		second.GetMotionProperties()->AddAngularVelocityStep(impulse * mTurn2);
	return true;
}

void TurnPart::WarmStart(Body &first, Body &second, float ratio)
{
	mTotal *= ratio;
	Apply(first, second, mTotal);
}

bool TurnPart::Solve(Body &first, Body &second, Vec3Arg axis, float least, float most)
{
	const float old = mTotal;
	mTotal = Clamp(old + mMass * (axis.Dot(first.GetAngularVelocity() - second.GetAngularVelocity()) - mSpring.GetBias(old)), least, most);
	return Apply(first, second, mTotal - old);
}

bool TurnPart::SolvePosition(Body &first, Body &second, float error, float baumgarte) const
{
	const float impulse = -mMass * baumgarte * error;
	if (first.IsDynamic())
		first.SubRotationStep(impulse * mTurn1);
	if (second.IsDynamic())
		second.AddRotationStep(impulse * mTurn2);
	return impulse != 0.0f;
}

// ── Joint ───────────────────────────────────────────────────────────────────

Joint::Joint(Body &first, Body &second, const mfjolt_joint_desc &desc) : Link(first, second), mFlags(desc.flags)
{
	mAnchor1 = Vec3(desc.frame1.position.x, desc.frame1.position.y, desc.frame1.position.z);
	mAnchor2 = Vec3(desc.frame2.position.x, desc.frame2.position.y, desc.frame2.position.z);
	In(desc.frame1.rotation, mFrame1); // checked by the caller
	In(desc.frame2.rotation, mFrame2);
	Set(desc.linear, desc.angular);
}

Joint::Hold Joint::HoldOf(const mfjolt_joint_axis *axes, uint32 *two) const
{
	uint32 locked = 0;
	for (uint32 i = 0; i < 3; ++i)
		if (IsLocked(axes[i]))
		{
			if (locked < 2)
				two[locked] = i;
			++locked;
		}

	return locked == 3 ? Hold::All : locked == 2 ? Hold::Two : Hold::Rows;
}

void Joint::Set(const mfjolt_joint_axis *linear, const mfjolt_joint_axis *angular)
{
	std::copy_n(linear, 3, mLinear);
	std::copy_n(angular, 3, mAngular);
	if ((mFlags & MFJOLT_JOINT_CONE) != 0)
		mAngular[1].lower = -FLT_MAX; // an angle between two lines has no way below 0, and a limit there would stop it on its way through
	const Hold old_linear = mLinearHold, old_angular = mAngularHold;
	mLinearHold = (mFlags & MFJOLT_JOINT_LENGTH) != 0 ? Hold::Rows : HoldOf(mLinear, mTwo);
	uint32 two[2] = {};
	mAngularHold = (mFlags & MFJOLT_JOINT_CONE) != 0 ? Hold::Rows : HoldOf(mAngular, two);
	if (mAngularHold == Hold::Two && two[0] == 0)
		mAngularHold = Hold::Rows; // Jolt's hinge turns about X
	mHasLinearDrives = mHasAngularDrives = false;
	for (uint32 i = 0; i < 3; ++i)
	{
		mHasLinearDrives |= HasMotor(mLinear[i]) || HasSpring(mLinear[i]);
		mHasAngularDrives |= HasMotor(mAngular[i]) || HasSpring(mAngular[i]);
	}

	if (old_linear != mLinearHold || old_angular != mAngularHold)
		ResetWarmStart();
}

mfjolt_joint_load Joint::GetLoad() const
{
	mfjolt_joint_load load = { 0.0f, 0.0f };
	if (mLinearHold == Hold::All)
		load.linear_impulse = mPin.GetTotalLambda().Length();
	else if (mLinearHold == Hold::Two)
		load.linear_impulse = mLine.GetTotalLambda().Length();
	if (mAngularHold == Hold::All)
		load.angular_impulse = mTurn.GetTotalLambda().Length();
	else if (mAngularHold == Hold::Two)
		load.angular_impulse = mHinge.GetTotalLambda().Length();
	for (const Row<AxisConstraintPart> &row : mLinearRows)
		load.linear_impulse += abs(row.mLimit.GetTotalLambda()) + abs(row.mMotor.GetTotalLambda()) + abs(row.mSpring.GetTotalLambda());
	for (const Row<TurnPart> &row : mAngularRows)
		load.angular_impulse += abs(row.mLimit.GetTotalLambda()) + abs(row.mSpring.GetTotalLambda());
	return load;
}

void Joint::ResetWarmStart()
{
	mPin.Deactivate();
	mLine.Deactivate();
	mTurn.Deactivate();
	mHinge.Deactivate();
	for (Row<AxisConstraintPart> &row : mLinearRows)
	{
		row.mLimit.Deactivate();
		row.mMotor.Deactivate();
		row.mSpring.Deactivate();
	}

	for (Row<TurnPart> &row : mAngularRows)
	{
		row.mLimit.Deactivate();
		row.mMotor.Deactivate();
		row.mSpring.Deactivate();
	}
}

// The turn of frame 2 in frame 1, for the axes in the mask `which` at least. As XYZ Euler angles, Rx(x) Ry(y) Rz(z): Bullet's generic 6-DOF joint (zlib licence) has the same order. Its rate is
// w = x' U0 + y' U1 + z' U2 with U0 frame 1's X, U2 frame 2's Z and U1 across both, so each angle changes about the dual of those three.
void Joint::Measure(Angle *angles, uint32 which) const
{
	const Quat world1 = World1(), world2 = World2();
	if ((mFlags & MFJOLT_JOINT_CONE) != 0)
	{
		const Vec3 x1 = world1.RotateAxisX(), x2 = world2.RotateAxisX();
		if ((which & 1) != 0)
		{
			const Quat q = world1.Conjugated() * world2;
			const Vec3 middle = x1 + x2; // the twist changes about it
			const float length = middle.Length();
			angles[0] = { length > 1.0e-4f ? middle / length : x1, Wrap(2.0f * ATan2(q.GetX(), q.GetW())), length > 1.0e-4f ? 2.0f / length : 1.0f };
		}

		if ((which & 2) != 0)
		{
			const Vec3 across = x1.Cross(x2);
			const float sin = across.Length();
			angles[1] = { sin > 1.0e-6f ? across / sin : x1.GetNormalizedPerpendicular(), ATan2(sin, x1.Dot(x2)), 1.0f };
		}

		return;
	}

	if (mAngularHold == Hold::Two)
	{
		const Quat q = world1.Conjugated() * world2;
		angles[0] = { world1.RotateAxisX(), Wrap(2.0f * ATan2(q.GetX(), q.GetW())), 1.0f };
		angles[1] = angles[2] = { Vec3::sAxisY(), 0.0f, 1.0f };
		return;
	}

	const Mat44 m = Mat44::sRotation(world1.Conjugated() * world2);
	const float m02 = m(0, 2);
	if (m02 >= 1.0f || m02 <= -1.0f)
	{
		const float x = ATan2(m(1, 0), m(1, 1));
		angles[0].mValue = m02 > 0.0f ? x : -x;
		angles[1].mValue = m02 > 0.0f ? 0.5f * JPH_PI : -0.5f * JPH_PI;
		angles[2].mValue = 0.0f;
	}
	else
	{
		angles[0].mValue = ATan2(-m(1, 2), m(2, 2));
		angles[1].mValue = ASin(m02);
		angles[2].mValue = ATan2(-m(0, 1), m(0, 0));
	}

	const Vec3 u0 = world1.RotateAxisX(), u2 = world2.RotateAxisZ();
	Vec3 u1 = u2.Cross(u0);
	const float across = u1.Length();
	u1 = across > 1.0e-6f ? u1 / across : world1.RotateAxisY();
	const float determinant = max(across, 0.05f); // near a Y of 90 degrees X and Z turn about one line, and the rates grow without end
	const Vec3 duals[3] = { u1.Cross(u2) / determinant, u1, u0.Cross(u1) / determinant };
	for (uint32 i = 0; i < 3; ++i)
	{
		const float length = duals[i].Length();
		angles[i].mAxis = length > 1.0e-6f ? duals[i] / length : AxisOf(world1, i);
		angles[i].mRate = length > 1.0e-6f ? length : 1.0f;
	}
}

Joint::Offset Joint::MeasureOffset(Vec3 *axes) const
{
	const Vec3 arm1 = mBody1->GetRotation() * Arm1();
	const Vec3 arm2 = mBody2->GetRotation() * Arm2();
	const Vec3 between = Vec3(mBody2->GetCenterOfMassPosition() - mBody1->GetCenterOfMassPosition()) + arm2 - arm1;
	if ((mFlags & MFJOLT_JOINT_LENGTH) != 0)
	{
		const float length = between.Length();
		axes[0] = length > 1.0e-6f ? between / length : Vec3::sAxisY();
		axes[1] = axes[2] = Vec3::sZero();
		return { arm1, arm2, between };
	}

	// Along axes that turn with body 1 the row acts where body 2's anchor is, on both bodies.
	const Quat world1 = World1();
	for (uint32 i = 0; i < 3; ++i)
		axes[i] = AxisOf(world1, i);
	return { arm1 + between, arm2, between };
}

// Prepares a limit or lock that a part does not already hold; false when the axis has none. A limit works before it is reached: it lets the bodies
// close the gap in this step and not cross it. One further away than `reach` is left out.
template <class Part>
bool Joint::SetLimit(Row<Part> &row, const mfjolt_joint_axis &axis, float value, float rate, bool angular, float delta, float reach, float &bias) const
{
	bias = 0.0f;
	const float old_min = row.mMin, old_max = row.mMax;
	bool near = true;
	if (Mode(axis) == MFJOLT_AXIS_FREE)
	{
		row.mLimit.Deactivate();
		return false;
	}

	if (IsLocked(axis) || axis.lower >= axis.upper)
	{
		row.mMin = -FLT_MAX;
		row.mMax = FLT_MAX;
	}
	else if (value - axis.lower <= axis.upper - value)
	{
		const float gap = angular ? Wrap(value - axis.lower) : value - axis.lower;
		row.mMin = 0.0f;
		row.mMax = FLT_MAX;
		bias = max(gap, 0.0f) / (delta * rate);
		near = gap < reach;
	}
	else
	{
		const float gap = angular ? Wrap(axis.upper - value) : axis.upper - value;
		row.mMin = -FLT_MAX;
		row.mMax = 0.0f;
		bias = -max(gap, 0.0f) / (delta * rate);
		near = gap < reach;
	}

	if (!near || old_min != row.mMin || old_max != row.mMax)
		row.mLimit.Deactivate(); // the impulse of the other limit
	return near;
}

// Every row counts on the pin, so the pin has to be solved after each.
bool Joint::SolveTurn(TurnPart &part, Vec3Arg axis, float least, float most)
{
	if (!part.IsActive())
		return false;
	const bool changed = part.Solve(*mBody1, *mBody2, axis, least, most);
	if (changed && mLinearHold == Hold::All)
		mPin.Solve(*mBody1, *mBody2);
	return changed;
}

void Joint::SetupVelocityConstraint(float delta)
{
	Body &first = *mBody1, &second = *mBody2;
	const Mat44 rotation1 = Mat44::sRotation(first.GetRotation()), rotation2 = Mat44::sRotation(second.GetRotation());
	mPin.Prepare(first, second, Arm1(), Arm2(), mLinearHold == Hold::All);
	mNearLimit = false;

	if (mAngularHold == Hold::All)
		mTurn.CalculateConstraintProperties(first, rotation1, second, rotation2);
	else if (mAngularHold == Hold::Two)
		mHinge.CalculateConstraintProperties(first, rotation1, World1().RotateAxisX(), second, rotation2, World2().RotateAxisX());
	if (mAngularHold != Hold::All || mHasAngularDrives)
	{
		Angle angles[3];
		Measure(angles, 7);
		const float turn_speed = mTurning.Length();
		for (uint32 i = 0; i < AngularRows(); ++i)
		{
			const mfjolt_joint_axis &axis = mAngular[i];
			Row<TurnPart> &row = mAngularRows[i];
			const Angle &angle = angles[i];
			row.mAxis = angle.mAxis;
			float bias;
			if (mAngularHold == Hold::All || (mAngularHold == Hold::Two && i > 0))
				row.mLimit.Deactivate();
			else if (SetLimit(row, axis, angle.mValue, angle.mRate, true, delta, (turn_speed * angle.mRate + cSuddenTurn) * delta, bias))
			{
				mNearLimit = true;
				row.mLimit.Prepare(mPin, angle.mAxis, bias);
			}

			if (HasMotor(axis))
			{
				row.mMotor.Prepare(mPin, angle.mAxis, -axis.motor_velocity / angle.mRate);
				row.mMotorMax = axis.motor_max * delta * angle.mRate;
			}
			else
				row.mMotor.Deactivate();

			if (HasSpring(axis))
				row.mSpring.PrepareSpring(mPin, angle.mAxis, delta, Wrap(angle.mValue - axis.spring_target) / angle.mRate,
					Frequency(axis.spring_frequency, delta), axis.spring_damping);
			else
				row.mSpring.Deactivate();
		}
	}

	if (mLinearHold != Hold::All || mHasLinearDrives)
	{
		Vec3 axes[3];
		const Offset offset = MeasureOffset(axes);
		if (mLinearHold == Hold::Two)
			mLine.CalculateConstraintProperties(first, rotation1, offset.mArm1, second, rotation2, offset.mArm2, axes[mTwo[0]], axes[mTwo[1]]);
		for (uint32 i = 0; i < LinearRows(); ++i)
		{
			const mfjolt_joint_axis &axis = mLinear[i];
			Row<AxisConstraintPart> &row = mLinearRows[i];
			row.mAxis = axes[i];
			const float value = offset.mBetween.Dot(axes[i]);
			float bias;
			if (mLinearHold == Hold::All || (mLinearHold == Hold::Two && IsLocked(axis)))
				row.mLimit.Deactivate();
			else if (SetLimit(row, axis, value, 1.0f, false, delta, FLT_MAX, bias))
				row.mLimit.CalculateConstraintProperties(first, offset.mArm1, second, offset.mArm2, axes[i], bias);

			if (HasMotor(axis))
			{
				row.mMotor.CalculateConstraintProperties(first, offset.mArm1, second, offset.mArm2, axes[i], -axis.motor_velocity);
				row.mMotorMax = axis.motor_max * delta;
			}
			else
				row.mMotor.Deactivate();

			if (HasSpring(axis))
				row.mSpring.CalculateConstraintPropertiesWithFrequencyAndDamping(delta, first, offset.mArm1, second, offset.mArm2, axes[i], 0.0f, value - axis.spring_target,
					Frequency(axis.spring_frequency, delta), axis.spring_damping);
			else
				row.mSpring.Deactivate();
		}
	}
}

void Joint::WarmStartVelocityConstraint(float ratio)
{
	Body &first = *mBody1, &second = *mBody2;
	for (Row<AxisConstraintPart> &row : mLinearRows)
	{
		row.mMotor.WarmStart(first, second, row.mAxis, ratio);
		row.mSpring.WarmStart(first, second, row.mAxis, ratio);
		row.mLimit.WarmStart(first, second, row.mAxis, ratio);
	}

	for (Row<TurnPart> &row : mAngularRows)
	{
		row.mMotor.WarmStart(first, second, ratio);
		row.mSpring.WarmStart(first, second, ratio);
		row.mLimit.WarmStart(first, second, ratio);
	}

	if (mAngularHold == Hold::All)
		mTurn.WarmStart(first, second, ratio);
	else if (mAngularHold == Hold::Two)
		mHinge.WarmStart(first, second, ratio);
	if (mLinearHold == Hold::All)
		mPin.WarmStart(first, second, ratio);
	else if (mLinearHold == Hold::Two)
		mLine.WarmStart(first, second, mLinearRows[mTwo[0]].mAxis, mLinearRows[mTwo[1]].mAxis, ratio);
}

bool Joint::SolveVelocityConstraint(float)
{
	Body &first = *mBody1, &second = *mBody2;
	bool changed = false;
	if (mHasAngularDrives)
		for (Row<TurnPart> &row : mAngularRows)
		{
			changed |= SolveTurn(row.mMotor, row.mAxis, -row.mMotorMax, row.mMotorMax);
			changed |= SolveTurn(row.mSpring, row.mAxis, -FLT_MAX, FLT_MAX);
		}

	if (mHasLinearDrives)
		for (Row<AxisConstraintPart> &row : mLinearRows)
		{
			if (row.mMotor.IsActive())
				changed |= row.mMotor.SolveVelocityConstraint(first, second, row.mAxis, -row.mMotorMax, row.mMotorMax);
			if (row.mSpring.IsActive())
				changed |= row.mSpring.SolveVelocityConstraint(first, second, row.mAxis, -FLT_MAX, FLT_MAX);
		}

	if (mAngularHold == Hold::All)
		changed |= mTurn.SolveVelocityConstraint(first, second);
	else
	{
		for (Row<TurnPart> &row : mAngularRows)
			changed |= SolveTurn(row.mLimit, row.mAxis, row.mMin, row.mMax);
		if (mAngularHold == Hold::Two)
			changed |= mHinge.SolveVelocityConstraint(first, second);
	}

	if (mLinearHold == Hold::All)
		changed |= mPin.Solve(first, second);
	else
	{
		for (Row<AxisConstraintPart> &row : mLinearRows)
			if (row.mLimit.IsActive())
				changed |= row.mLimit.SolveVelocityConstraint(first, second, row.mAxis, row.mMin, row.mMax);
		if (mLinearHold == Hold::Two)
			changed |= mLine.SolveVelocityConstraint(first, second, mLinearRows[mTwo[0]].mAxis, mLinearRows[mTwo[1]].mAxis);
	}

	mTurning = second.GetAngularVelocity() - first.GetAngularVelocity();
	return changed;
}

bool Joint::SolvePositionConstraint(float, float baumgarte)
{
	Body &first = *mBody1, &second = *mBody2;
	bool changed = false;
	if (mAngularHold == Hold::All)
	{
		mTurn.CalculateConstraintProperties(first, Mat44::sRotation(first.GetRotation()), second, Mat44::sRotation(second.GetRotation()));
		changed |= mTurn.SolvePositionConstraint(first, second, mFrame2 * mFrame1.Conjugated(), baumgarte);
	}
	else
	{
		if (mAngularHold == Hold::Two)
		{
			const Vec3 x1 = World1().RotateAxisX(), x2 = World2().RotateAxisX();
			if (x1.Cross(x2).LengthSq() > Square(cInPlaceAngle) || x1.Dot(x2) < 0.0f)
			{
				mHinge.CalculateConstraintProperties(first, Mat44::sRotation(first.GetRotation()), x1, second, Mat44::sRotation(second.GetRotation()), x2);
				changed |= mHinge.SolvePositionConstraint(first, second, baumgarte);
			}
		}

		for (uint32 i = 0; i < (!mNearLimit ? 0u : mAngularHold == Hold::Two ? 1u : AngularRows()); ++i)
		{
			if (Mode(mAngular[i]) == MFJOLT_AXIS_FREE)
				continue;
			Angle angles[3];
			Measure(angles, 1u << i); // again for each: the one before turned the bodies
			const float past = Past(mAngular[i], angles[i].mValue, true);
			if (abs(past) < cInPlaceAngle)
				continue;
			TurnPart part;
			part.Prepare(mPin, angles[i].mAxis, 0.0f);
			if (part.IsActive() && part.SolvePosition(first, second, past / angles[i].mRate, baumgarte))
			{
				changed = true;
				if (mLinearHold == Hold::All)
					mPin.SolvePosition(first, second, baumgarte);
			}
		}
	}

	if (mLinearHold == Hold::All)
		return mPin.SolvePosition(first, second, baumgarte) || changed;

	Vec3 axes[3];
	if (mLinearHold == Hold::Two)
	{
		const Offset offset = MeasureOffset(axes);
		mLine.CalculateConstraintProperties(first, Mat44::sRotation(first.GetRotation()), offset.mArm1, second, Mat44::sRotation(second.GetRotation()), offset.mArm2,
			axes[mTwo[0]], axes[mTwo[1]]);
		changed |= mLine.SolvePositionConstraint(first, second, offset.mBetween, axes[mTwo[0]], axes[mTwo[1]], baumgarte);
	}

	for (uint32 i = 0; i < LinearRows(); ++i)
	{
		if (Mode(mLinear[i]) == MFJOLT_AXIS_FREE || (mLinearHold == Hold::Two && IsLocked(mLinear[i])))
			continue;
		const Offset offset = MeasureOffset(axes);
		const float past = Past(mLinear[i], offset.mBetween.Dot(axes[i]), false);
		if (past == 0.0f)
			continue;
		AxisConstraintPart part;
		part.CalculateConstraintProperties(first, offset.mArm1, second, offset.mArm2, axes[i]);
		if (part.IsActive())
			changed |= part.SolvePositionConstraint(first, second, axes[i], past, baumgarte);
	}

	return changed;
}

void Joint::SaveState(StateRecorder &stream) const
{
	Link::SaveState(stream);
	stream.Write(mTurning);
	mPin.SaveState(stream);
	mLine.SaveState(stream);
	mTurn.SaveState(stream);
	mHinge.SaveState(stream);
	for (uint32 i = 0; i < 3; ++i)
	{
		mLinearRows[i].mLimit.SaveState(stream);
		mLinearRows[i].mMotor.SaveState(stream);
		mLinearRows[i].mSpring.SaveState(stream);
		mAngularRows[i].mLimit.SaveState(stream);
		mAngularRows[i].mMotor.SaveState(stream);
		mAngularRows[i].mSpring.SaveState(stream);
	}
}

void Joint::RestoreState(StateRecorder &stream)
{
	Link::RestoreState(stream);
	stream.Read(mTurning);
	mPin.RestoreState(stream);
	mLine.RestoreState(stream);
	mTurn.RestoreState(stream);
	mHinge.RestoreState(stream);
	for (uint32 i = 0; i < 3; ++i)
	{
		mLinearRows[i].mLimit.RestoreState(stream);
		mLinearRows[i].mMotor.RestoreState(stream);
		mLinearRows[i].mSpring.RestoreState(stream);
		mAngularRows[i].mLimit.RestoreState(stream);
		mAngularRows[i].mMotor.RestoreState(stream);
		mAngularRows[i].mSpring.RestoreState(stream);
	}
}

// ── Pull ────────────────────────────────────────────────────────────────────

void Pull::Set(const mfjolt_pull &pull)
{
	In(pull.target.rotation, mRotation); // stays as it was for one without a direction
	mPosition = Vec3(pull.target.position.x, pull.target.position.y, pull.target.position.z);
	mTurn.mOn = pull.angular_frequency > 0.0f && pull.max_torque > 0.0f;
	mTurn.mFrequency = pull.angular_frequency;
	mTurn.mDamping = pull.angular_damping;
	mTurn.mMax = pull.max_torque;
	mMove.mOn = pull.linear_frequency > 0.0f && pull.max_force > 0.0f;
	mMove.mFrequency = pull.linear_frequency;
	mMove.mDamping = pull.linear_damping;
	mMove.mMax = pull.max_force;
}

void Pull::ResetWarmStart()
{
	mTurn.mTotal = mMove.mTotal = Vec3::sZero();
}

// Erin Catto's soft constraint, with three axes solved at once so that the limit is one of the whole force and not of each axis.
void Pull::Spring::Prepare(float delta, Vec3Arg error)
{
	const float omega = 2.0f * JPH_PI * mFrequency; // stable at any
	const float a1 = 2.0f * mDamping + delta * omega;
	const float a2 = delta * omega * a1;
	mMassScale = a2 / (1.0f + a2);
	mBias = error * (omega / a1);
}

Vec3 Pull::Spring::Solve(Vec3Arg velocity, float delta)
{
	const Vec3 old = mTotal;
	mTotal -= mMassScale * mMass.Multiply3x3(velocity + mBias) + (1.0f - mMassScale) * old;
	const float length = mTotal.Length(), most = mMax * delta;
	if (length > most)
		mTotal *= most / length;
	return mTotal - old;
}

void Pull::Turn(Vec3Arg impulse)
{
	if (mBody1->IsDynamic())
		mBody1->GetMotionProperties()->SubAngularVelocityStep(InverseInertia(*mBody1).Multiply3x3(impulse));
	if (mBody2->IsDynamic())
		mBody2->GetMotionProperties()->AddAngularVelocityStep(InverseInertia(*mBody2).Multiply3x3(impulse));
}

void Pull::Move(Vec3Arg impulse)
{
	if (mBody1->IsDynamic())
		mBody1->GetMotionProperties()->SubLinearVelocityStep(impulse * mBody1->GetMotionProperties()->GetInverseMass());
	if (mBody2->IsDynamic())
		mBody2->GetMotionProperties()->AddLinearVelocityStep(impulse * mBody2->GetMotionProperties()->GetInverseMass());
}

void Pull::SetupVelocityConstraint(float delta)
{
	if (mTurn.mOn)
	{
		Quat still = (mBody1->GetRotation() * mRotation * mBody2->GetRotation().Conjugated()).Normalized();
		if (still.GetW() < 0.0f)
			still = -still; // the short way round
		const Vec3 sine = still.GetXYZ();
		const float length = sine.Length();
		const Vec3 turn = length < 1.0e-7f ? 2.0f * sine : sine * (2.0f * ATan2(length, still.GetW()) / length);
		mTurn.Prepare(delta, -turn);
		const Mat44 inverse = InverseInertia(*mBody1) + InverseInertia(*mBody2);
		if (!mTurn.mMass.SetInversed3x3(inverse))
			mTurn.mMass = Mat44::sZero();
	}
	else
		mTurn.mTotal = Vec3::sZero();

	if (mMove.mOn)
	{
		// Between the bodies' origins, and at the centres of mass: a shape with its centre elsewhere is for bodies that do not move.
		const Vec3 centre1 = mBody1->GetRotation() * mBody1->GetShape()->GetCenterOfMass();
		const Vec3 centre2 = mBody2->GetRotation() * mBody2->GetShape()->GetCenterOfMass();
		const Vec3 between = Vec3(mBody2->GetCenterOfMassPosition() - mBody1->GetCenterOfMassPosition()) - centre2 + centre1;
		mMove.Prepare(delta, between - mBody1->GetRotation() * mPosition);
		const float inverse = (mBody1->IsDynamic() ? mBody1->GetMotionProperties()->GetInverseMass() : 0.0f) +
			(mBody2->IsDynamic() ? mBody2->GetMotionProperties()->GetInverseMass() : 0.0f);
		mMove.mMass = Mat44::sScale(inverse > 0.0f ? 1.0f / inverse : 0.0f);
	}
	else
		mMove.mTotal = Vec3::sZero();
}

void Pull::WarmStartVelocityConstraint(float ratio)
{
	mTurn.mTotal *= ratio;
	mMove.mTotal *= ratio;
	Turn(mTurn.mTotal);
	Move(mMove.mTotal);
}

bool Pull::SolveVelocityConstraint(float delta)
{
	Vec3 turn = Vec3::sZero(), move = Vec3::sZero();
	if (mTurn.mOn)
	{
		turn = mTurn.Solve(mBody2->GetAngularVelocity() - mBody1->GetAngularVelocity(), delta);
		Turn(turn);
	}

	if (mMove.mOn)
	{
		move = mMove.Solve(mBody2->GetLinearVelocity() - mBody1->GetLinearVelocity(), delta);
		Move(move);
	}

	return turn != Vec3::sZero() || move != Vec3::sZero();
}

void Pull::SaveState(StateRecorder &stream) const
{
	Link::SaveState(stream);
	stream.Write(mTurn.mTotal);
	stream.Write(mMove.mTotal);
}

void Pull::RestoreState(StateRecorder &stream)
{
	Link::RestoreState(stream);
	stream.Read(mTurn.mTotal);
	stream.Read(mMove.mTotal);
}

namespace
{
Body *BodyOf(mfjolt_world &world, uint32_t id) { return id == MFJOLT_NO_BODY ? &Body::sFixedToWorld : world.Find(id); }

Link *Of(mfjolt_joint *joint) { return reinterpret_cast<Link *>(joint); }

mfjolt_joint *Add(mfjolt_world &world, Link *link)
{
	link->AddRef(); // the caller's, until mfjolt_joints_remove
	world.mSystem.AddConstraint(link);
	return reinterpret_cast<mfjolt_joint *>(link);
}

bool FindBoth(mfjolt_world *world, uint32_t body1, uint32_t body2, Body *&first, Body *&second)
{
	first = world == nullptr ? nullptr : BodyOf(*world, body1);
	second = world == nullptr ? nullptr : BodyOf(*world, body2);
	if (first != nullptr && second != nullptr && first != second)
		return true;
	Fail("a joint needs two bodies of the world, or one and MFJOLT_NO_BODY");
	return false;
}

bool Holds(const mfjolt_joint_axis &axis)
{
	return !std::isnan(axis.lower) && !std::isnan(axis.upper) && std::isfinite(axis.motor_velocity) && axis.motor_max >= 0.0f &&
		std::isfinite(axis.spring_target) && std::isfinite(axis.spring_frequency) && axis.spring_damping >= 0.0f && std::isfinite(axis.spring_damping);
}
} // namespace
} // namespace mfjolt

using namespace mfjolt;

extern "C" {

MFJOLT_API mfjolt_joint *mfjolt_joint_add(mfjolt_world *world, const mfjolt_joint_desc *desc)
{
	Body *first, *second;
	Quat unused;
	if (desc == nullptr || !Finite(desc->frame1.position) || !Finite(desc->frame2.position) || !In(desc->frame1.rotation, unused) || !In(desc->frame2.rotation, unused))
	{
		Fail("a joint's frame is not a place");
		return nullptr;
	}

	for (uint32 i = 0; i < 3; ++i)
		if (!Holds(desc->linear[i]) || !Holds(desc->angular[i]))
		{
			Fail("a joint's axis has a value that is not a number, or a negative maximum");
			return nullptr;
		}

	return FindBoth(world, desc->body1, desc->body2, first, second) ? Add(*world, new Joint(*first, *second, *desc)) : nullptr;
}

MFJOLT_API void mfjolt_joint_set(mfjolt_joint *joint, const mfjolt_joint_axis *linear, const mfjolt_joint_axis *angular)
{
	for (uint32 i = 0; i < 3; ++i)
		if (!Holds(linear[i]) || !Holds(angular[i]))
			return;
	static_cast<Joint *>(Of(joint))->Set(linear, angular);
}

MFJOLT_API void mfjolt_joint_set_enabled(mfjolt_joint *joint, int32_t enabled)
{
	Of(joint)->SetEnabled(enabled != 0);
	Of(joint)->ResetWarmStart();
}

MFJOLT_API void mfjolt_joint_remove(mfjolt_world *world, mfjolt_joint *joint)
{
	if (world == nullptr || joint == nullptr)
		return;
	world->mSystem.RemoveConstraint(Of(joint));
	Of(joint)->Release();
}

MFJOLT_API void mfjolt_joints_read(const mfjolt_joint *const *joints, mfjolt_joint_load *loads, uint32_t count)
{
	for (uint32_t i = 0; i < count; ++i)
	{
		const Link *link = reinterpret_cast<const Link *>(joints[i]);
		loads[i] = link->GetEnabled() ? link->GetLoad() : mfjolt_joint_load { 0.0f, 0.0f };
	}
}

MFJOLT_API mfjolt_joint *mfjolt_pull_add(mfjolt_world *world, uint32_t body1, uint32_t body2)
{
	Body *first, *second;
	return FindBoth(world, body1, body2, first, second) ? Add(*world, new Pull(*first, *second)) : nullptr;
}

MFJOLT_API void mfjolt_pulls_set(mfjolt_joint *const *pulls, const mfjolt_pull *settings, uint32_t count)
{
	for (uint32_t i = 0; i < count; ++i)
		static_cast<Pull *>(Of(pulls[i]))->Set(settings[i]);
}

} // extern "C"
