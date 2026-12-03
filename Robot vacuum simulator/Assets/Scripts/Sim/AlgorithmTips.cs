using System.Linq;
using RobotVacuum.LevelEditor;
using UnityEngine.UIElements;

namespace RobotVacuum.Sim.Control
{
    /// <summary>
    /// Hover blurbs for an algorithm dropdown: while its list is open, resting the pointer on an algorithm's name shows
    /// <see cref="AlgorithmCatalog.Blurb"/> just right of the list, level with that name, after the app's usual
    /// tooltip delay. It goes as soon as the pointer leaves the name, a name is picked, or the list closes.
    ///
    /// The list is Unity's own dropdown menu, built fresh each time the field opens and placed on the panel root, so
    /// its rows can't be reached in advance: when the field opens, the open menu is found and its rows hooked then.
    /// Rows are matched to algorithms by name (the catalog keeps names unique).
    /// </summary>
    public static class AlgorithmTips
    {
        const string MenuClass = "unity-base-dropdown";
        const string ItemClass = "unity-base-dropdown__item";
        const string LabelClass = "unity-base-dropdown__label";
        const string HookedClass = "rv-algorithm-tips";
        const string TooltipClass = "le-tooltip--algorithm";

        // The menu opens during the field's own event handling; look for it on the next frames.
        const int FramesToLook = 5;

        public static void Attach(DropdownField field)
        {
            if (field == null) return;
            field.RegisterCallback<PointerDownEvent>(_ => LookForMenu(field, FramesToLook), TrickleDown.TrickleDown);
            field.RegisterCallback<NavigationSubmitEvent>(_ => LookForMenu(field, FramesToLook), TrickleDown.TrickleDown);
        }

        static void LookForMenu(DropdownField field, int framesLeft)
        {
            field.schedule.Execute(() =>
            {
                if (field.panel == null) return;
                var menu = field.panel.visualTree.Query(className: MenuClass).ToList()
                    .FirstOrDefault(m => !m.ClassListContains(HookedClass));
                if (menu != null) Hook(menu);
                else if (framesLeft > 1) LookForMenu(field, framesLeft - 1);
            });
        }

        static void Hook(VisualElement menu)
        {
            menu.AddToClassList(HookedClass);
            menu.RegisterCallback<DetachFromPanelEvent>(_ => OverlayLayer.Current?.HideTooltip());

            var entries = AlgorithmCatalog.Entries;
            foreach (var row in menu.Query(className: ItemClass).ToList())
            {
                string name = row.Q<Label>(className: LabelClass)?.text;
                var entry = entries.FirstOrDefault(e => e.Name == name);
                string blurb = AlgorithmCatalog.Blurb(entry);
                if (string.IsNullOrEmpty(blurb)) continue;

                row.RegisterCallback<PointerEnterEvent>(_ => OverlayLayer.Current?.ScheduleTooltip(row, blurb, TooltipSide.Right, TooltipClass));
                row.RegisterCallback<PointerLeaveEvent>(_ => OverlayLayer.Current?.HideTooltip());
                row.RegisterCallback<PointerDownEvent>(_ => OverlayLayer.Current?.HideTooltip(), TrickleDown.TrickleDown);
            }
        }
    }
}
