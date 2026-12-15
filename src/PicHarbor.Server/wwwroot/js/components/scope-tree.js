/**
 * Shared recursive subfolder tree selector (mirrors WPF ScopeFolderTreeControl).
 * Renders a compact checkbox tree; selecting a parent toggles all descendant paths.
 */
export function renderScopeTree(container, nodes, selectedSet, onChange) {
  container.innerHTML = "";
  if (!Array.isArray(nodes) || nodes.length === 0) {
    return;
  }

  function collectPaths(node, acc) {
    if (node.relativePath) acc.push(node.relativePath);
    if (Array.isArray(node.children)) {
      for (const child of node.children) collectPaths(child, acc);
    }
    return acc;
  }

  function buildList(listNodes, depth) {
    const ul = document.createElement("div");
    ul.className = depth === 0 ? "scope-tree" : "scope-tree-children";

    for (const node of listNodes) {
      const hasChildren = Array.isArray(node.children) && node.children.length > 0;
      const allPaths = collectPaths(node, []);
      const checkedCount = allPaths.filter((p) => selectedSet.has(p)).length;

      const row = document.createElement("label");
      row.className = "scope-tree-row";

      const cb = document.createElement("input");
      cb.type = "checkbox";
      cb.checked = allPaths.length > 0 && checkedCount === allPaths.length;
      cb.indeterminate = checkedCount > 0 && checkedCount < allPaths.length;
      cb.addEventListener("change", () => {
        if (cb.checked) {
          for (const p of allPaths) selectedSet.add(p);
        } else {
          for (const p of allPaths) selectedSet.delete(p);
        }
        renderScopeTree(container, nodes, selectedSet, onChange);
        onChange();
      });

      const name = document.createElement("span");
      name.className = "scope-tree-name mono";
      name.textContent = node.name || node.relativePath;

      row.append(cb, name);
      ul.appendChild(row);

      if (hasChildren) {
        ul.appendChild(buildList(node.children, depth + 1));
      }
    }

    return ul;
  }

  container.appendChild(buildList(nodes, 0));
}
