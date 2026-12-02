using TMPro;
using UnityEngine;

namespace Mimic
{
    /// <summary>
    /// The floating name the game shows when you look at another player, for the mimic's player form.
    /// Built from the game's own name prefab; fades in/out like WorldSpaceUIPlayerName and is placed
    /// on screen like WorldSpaceUIChild (not inherited: our classes don't derive from game classes,
    /// so they load in the Unity project against the generated stubs).
    /// </summary>
    internal class MimicNameTag : MonoBehaviour
    {
        private TextMeshProUGUI text;
        private RectTransform rect;
        private Transform feet;
        private float headHeight = 1.5f;
        private Vector3 followTarget, worldPosition;
        private float followTargetY;
        private float showTimer, showTimeTotal, showTimeTotalResetTimer;
        internal bool hidden;

        public static MimicNameTag Create(Transform feet, string playerName, float headHeight)
        {
            var parent = WorldSpaceUIParent.instance;
            if (!parent || !parent.playerNamePrefab) return null;
            var go = Instantiate(parent.playerNamePrefab, parent.transform.position, parent.transform.rotation, parent.transform);
            go.name = "MimicNameTag";
            var original = go.GetComponent<WorldSpaceUIPlayerName>();
            var text = original ? original.text : go.GetComponentInChildren<TextMeshProUGUI>(true);
            if (original) DestroyImmediate(original); // it would destroy itself without a real player
            if (!text) { Destroy(go); return null; }

            var tag = go.AddComponent<MimicNameTag>();
            tag.text = text;
            tag.rect = go.GetComponent<RectTransform>();
            tag.feet = feet;
            tag.headHeight = headHeight;
            tag.followTarget = feet.position;
            text.text = playerName;
            text.color = new Color(1f, 1f, 1f, 0f);
            return tag;
        }

        public void SetName(string playerName, float height)
        {
            if (text) text.text = playerName;
            headHeight = height;
        }

        public void Show()
        {
            showTimeTotal += 0.25f;
            showTimeTotalResetTimer = 0.5f;
            if (showTimeTotal >= 1f) showTimer = 0.5f;
        }

        private void Update()
        {
            if (!feet || !text) { Destroy(gameObject); return; }
            if (showTimeTotalResetTimer > 0f && (showTimeTotalResetTimer -= Time.deltaTime) <= 0f) showTimeTotal = 0f;

            if (hidden || SpectateCamera.instance || showTimer <= 0f)
                text.color = Color.Lerp(text.color, new Color(1f, 1f, 1f, 0f), Time.deltaTime * 20f);
            else
            {
                showTimer -= Time.deltaTime;
                text.color = Color.Lerp(text.color, new Color(1f, 1f, 1f, 0.5f), Time.deltaTime * 5f);
            }

            followTarget = Vector3.Lerp(followTarget, feet.position, Time.deltaTime * 30f);
            float y = headHeight + 0.35f;
            followTargetY = Mathf.Lerp(followTargetY, y, Time.deltaTime * (Mathf.Abs(followTargetY - y) > 0.2f ? 20f : 3f));
            worldPosition = followTarget + Vector3.up * followTargetY;
            if (rect) rect.anchoredPosition = SemiFunc.UIWorldToCanvasPosition(worldPosition);
            var cam = Camera.main;
            if (cam) text.fontSize = 20f - Vector3.Distance(worldPosition, cam.transform.position);
        }
    }
}
