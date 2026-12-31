document.querySelector("select").addEventListener("change", event => {
  document.querySelector("iframe").style.width = `min(${event.target.value}px,94vw)`;
});
