window.swlwPolicyDialog = {
  show: (dialog) => {
    if (!dialog.isConnected || dialog.open) return;
    dialog.oncancel = (event) => {
      event.preventDefault();
      dialog.querySelector("[data-policy-close]").click();
    };
    dialog.showModal();
  },
  close: (dialog) => {
    if (dialog.open) dialog.close();
  },
};
