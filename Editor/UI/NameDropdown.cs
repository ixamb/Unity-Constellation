using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.IMGUI.Controls;
using UnityEngine;

namespace Constellation.Editor.UI
{
    /// <summary>Searchable list of names, in groups; a single group is listed directly.</summary>
    internal sealed class NameDropdown : AdvancedDropdown
    {
        private readonly string _title;
        private readonly List<(string title, List<string> names)> _groups;
        private readonly Action<string> _picked;

        public NameDropdown(string title, IEnumerable<(string title, List<string> names)> groups, Action<string> picked) : base(new AdvancedDropdownState())
        {
            _title = title;
            _groups = groups.Where(g => g.names.Count > 0).ToList();
            _picked = picked;
            minimumSize = new Vector2(320f, 300f);
        }

        protected override AdvancedDropdownItem BuildRoot()
        {
            AdvancedDropdownItem root = new(_title);
            foreach ((string title, List<string> names) in _groups)
            {
                AdvancedDropdownItem parent = root;
                if (_groups.Count > 1)
                    root.AddChild(parent = new AdvancedDropdownItem(title));
                foreach (string name in names)
                    parent.AddChild(new AdvancedDropdownItem(name));
            }
            return root;
        }

        protected override void ItemSelected(AdvancedDropdownItem item) => _picked(item.name);
    }
}
