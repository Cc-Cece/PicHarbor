const SPRITE_URL = "/icons/pcl-icons.svg";

export function icon(name, cls = "") {
  const id = name.startsWith("pcl-") ? name : `pcl-${name}`;
  const className = cls ? `pcl-icon ${cls}` : "pcl-icon";
  return `<svg class="${className}" aria-hidden="true"><use href="${SPRITE_URL}#${id}"></use></svg>`;
}

export function iconEl(name, cls = "") {
  const tpl = document.createElement("template");
  tpl.innerHTML = icon(name, cls).trim();
  return tpl.content.firstElementChild;
}
