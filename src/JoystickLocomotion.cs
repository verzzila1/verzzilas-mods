using UnityEngine;
using UnityEngine.XR;

namespace GorillaLegsJoystick
{
    /// <summary>
    /// Controller thumbstick walking via ControllerInputPoller (SteamVR / ALVR / Quest Link / OpenXR)
    /// strictly grounded on walkable surfaces (up to 5.00x leg reach / branch height — NO mid-air flying),
    /// with instant braking on grounded stick release, slope/step-up assist, A-button jumping, and live stick speed telemetry.
    /// </summary>
    public class JoystickLocomotion : MonoBehaviour
    {
        public static float CurrentStickSpeed { get; private set; }
        public static float SpiderCrawlPhase { get; private set; }

        private const float MaxWalkableHeightAboveFloor = 4.35f;

        private bool _wasMovingWithStick;
        private bool _wasJumpHeld;
        private float _lastGroundedTime = -10f;

        private Vector2 ReadStickAxes(out bool sprintHeld, out bool jumpHeld)
        {
            Vector2 leftStick = Vector2.zero;
            Vector2 rightStick = Vector2.zero;
            sprintHeld = false;
            jumpHeld = false;

            var poller = ControllerInputPoller.instance;
            if (poller != null)
            {
                leftStick = poller.leftControllerPrimary2DAxis;
                rightStick = poller.rightControllerPrimary2DAxis;

                if (poller.leftControllerIndexFloat > 0.5f || poller.rightControllerIndexFloat > 0.5f)
                {
                    sprintHeld = true;
                }
                if (poller.rightControllerPrimaryButton)
                {
                    jumpHeld = true;
                }
            }

            if (leftStick.sqrMagnitude < 0.01f)
            {
                InputDevice leftDev = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
                if (leftDev.isValid)
                {
                    leftDev.TryGetFeatureValue(CommonUsages.primary2DAxis, out leftStick);
                    if (leftDev.TryGetFeatureValue(CommonUsages.trigger, out float trigL) && trigL > 0.5f)
                        sprintHeld = true;
                }
            }

            InputDevice rightDev = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            if (rightDev.isValid)
            {
                if (rightStick.sqrMagnitude < 0.01f)
                    rightDev.TryGetFeatureValue(CommonUsages.primary2DAxis, out rightStick);
                if (rightDev.TryGetFeatureValue(CommonUsages.trigger, out float trigR) && trigR > 0.5f)
                    sprintHeld = true;
                if (!jumpHeld && rightDev.TryGetFeatureValue(CommonUsages.primaryButton, out bool aBtn) && aBtn)
                    jumpHeld = true;
            }

            if (!jumpHeld && BepInEx.UnityInput.Current.GetKey(KeyCode.Space))
            {
                jumpHeld = true;
            }

            int choice = Plugin.StickChoice.Value;
            if (choice == 1) return leftStick;
            if (choice == 2) return rightStick;

            return (leftStick.sqrMagnitude >= rightStick.sqrMagnitude) ? leftStick : rightStick;
        }

        private static bool CheckWalkableGroundBelow(
            GorillaLocomotion.GTPlayer player,
            float maxDist,
            out RaycastHit groundHit)
        {
            groundHit = default;
            if (player == null || player.bodyCollider == null) return false;

            Vector3 origin = player.bodyCollider.bounds.center + Vector3.up * 0.06f;
            float castDist = maxDist + 0.06f;
            int mask = player.locomotionEnabledLayers;

            if (Physics.Raycast(origin, Vector3.down, out RaycastHit rayHit, castDist, mask, QueryTriggerInteraction.Ignore) &&
                rayHit.normal.y > 0.45f)
            {
                groundHit = rayHit;
                return true;
            }

            float sphereRadius = 0.14f * Mathf.Clamp(SizeManager.LocalScale, 0.35f, 2.0f);
            if (Physics.SphereCast(origin, sphereRadius, Vector3.down, out RaycastHit sphHit, castDist, mask, QueryTriggerInteraction.Ignore) &&
                sphHit.normal.y > 0.45f)
            {
                groundHit = sphHit;
                return true;
            }

            return false;
        }

        private void FixedUpdate()
        {
            var player = GorillaLocomotion.GTPlayer.Instance;
            if (player == null || player.headCollider == null) return;

            Rigidbody rb = (player.bodyCollider != null && player.bodyCollider.attachedRigidbody != null)
                ? player.bodyCollider.attachedRigidbody
                : player.GetComponent<Rigidbody>();
            if (rb == null) return;

            Vector3 currentVel = rb.linearVelocity;
            bool isSpider = (Plugin.BodyPoseMode == 1 && Plugin.ActiveEmote == 0);
            bool legsStanding = Plugin.LegsEnabled.Value && Plugin.StandOnLegs.Value && player.bodyCollider != null;

            float playerScale = SizeManager.LocalScale;
            float colScaleY = player.bodyCollider != null ? Mathf.Max(0.20f, Mathf.Abs(player.bodyCollider.transform.lossyScale.y)) : playerScale;
            float bodyHalfH = (player.bodyCollider != null ? player.bodyCollider.height * 0.5f : 0.25f) * colScaleY;
            float len = Mathf.Clamp(Plugin.LegLength.Value, 0.70f, 5.00f);
            float legReach = (isSpider ? Mathf.Clamp(0.46f * Mathf.Min(len, 2.5f), 0.36f, 1.30f) : (0.788f * len)) * playerScale;
            float scaleCap = Mathf.Max(1.0f, playerScale);

            float groundCheckDist = legsStanding
                ? Mathf.Min(bodyHalfH + legReach + 0.28f * scaleCap, MaxWalkableHeightAboveFloor * scaleCap)
                : (bodyHalfH + 0.26f * scaleCap);

            bool grounded = CheckWalkableGroundBelow(player, groundCheckDist, out RaycastHit groundHit);
            if (grounded)
            {
                _lastGroundedTime = Time.unscaledTime;
            }

            Vector2 stick = ReadStickAxes(out bool sprint, out bool jumpHeld);
            bool jumpJustPressed = jumpHeld && !_wasJumpHeld;
            _wasJumpHeld = jumpHeld;

            bool canCoyoteJump = (Time.unscaledTime - _lastGroundedTime) <= 0.14f;
            float nextY = currentVel.y;

            if (Plugin.JumpEnabled.Value && jumpJustPressed && canCoyoteJump)
            {
                nextY = Mathf.Max(nextY, Mathf.Clamp(Plugin.JumpForce.Value, 4.0f, 11.0f));
                _lastGroundedTime = -10f;
                if (GorillaTagger.Instance != null)
                {
                    GorillaTagger.Instance.StartVibration(false, 0.12f, 0.03f);
                }
            }

            bool canStickWalk = grounded || (Time.unscaledTime - _lastGroundedTime) <= 0.06f;

            if (!Plugin.JoystickMoveEnabled.Value || !canStickWalk)
            {
                CurrentStickSpeed = 0f;
                _wasMovingWithStick = false;
                if (Mathf.Abs(nextY - currentVel.y) > 0.01f)
                {
                    rb.linearVelocity = new Vector3(currentVel.x, nextY, currentVel.z);
                }
                return;
            }

            if (stick.magnitude <= 0.12f)
            {
                CurrentStickSpeed = 0f;
                if (_wasMovingWithStick)
                {
                    _wasMovingWithStick = false;
                    rb.linearVelocity = new Vector3(0f, nextY, 0f);
                    return;
                }

                if (legsStanding && grounded && nextY <= 0.5f)
                {
                    float horizSq = currentVel.x * currentVel.x + currentVel.z * currentVel.z;
                    if (horizSq > 0.0001f && horizSq < 4.0f)
                    {
                        rb.linearVelocity = new Vector3(0f, nextY, 0f);
                        return;
                    }
                }

                if (Mathf.Abs(nextY - currentVel.y) > 0.01f)
                {
                    rb.linearVelocity = new Vector3(currentVel.x, nextY, currentVel.z);
                }
                return;
            }

            _wasMovingWithStick = true;
            float baseWalk = Mathf.Clamp(Plugin.WalkSpeed.Value, 2.0f, 100.0f);
            float speed = baseWalk * (sprint ? Plugin.SprintMultiplier.Value : 1f);
            CurrentStickSpeed = stick.magnitude * speed;
            float animSpeed = Mathf.Clamp(CurrentStickSpeed, 0.5f, 18f);
            SpiderCrawlPhase += animSpeed * Time.fixedDeltaTime * 3.2f;

            Transform head = player.headCollider.transform;
            Vector3 forward = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
            Vector3 right = Vector3.ProjectOnPlane(head.right, Vector3.up).normalized;

            Vector3 moveInput = forward * stick.y + right * stick.x;
            if (moveInput.sqrMagnitude > 1f) moveInput.Normalize();

            Vector3 targetVel = moveInput * speed;

            if (legsStanding && grounded)
            {
                if (groundHit.normal.y > 0.50f)
                {
                    Vector3 slopeVel = Vector3.ProjectOnPlane(targetVel, groundHit.normal);
                    targetVel.x = slopeVel.x;
                    targetVel.z = slopeVel.z;
                    if (slopeVel.y > nextY)
                    {
                        nextY = slopeVel.y;
                    }
                }

                Vector3 flatDir = new Vector3(moveInput.x, 0f, moveInput.z);
                if (flatDir.sqrMagnitude > 0.04f)
                {
                    Vector3 ankleOrigin = groundHit.point + Vector3.up * 0.14f;
                    if (Physics.Raycast(ankleOrigin, flatDir.normalized, 0.36f, player.locomotionEnabledLayers, QueryTriggerInteraction.Ignore))
                    {
                        Vector3 kneeOrigin = groundHit.point + Vector3.up * 0.38f;
                        if (!Physics.Raycast(kneeOrigin, flatDir.normalized, 0.42f, player.locomotionEnabledLayers, QueryTriggerInteraction.Ignore))
                        {
                            nextY = Mathf.Max(nextY, 2.6f);
                        }
                    }
                }
            }

            rb.linearVelocity = new Vector3(targetVel.x, nextY, targetVel.z);
        }
    }
}
