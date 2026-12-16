// Minimal Electron app used by the WinMcp integration tests. Run: electron.exe <this folder>
const { app, BrowserWindow } = require('electron');
const path = require('path');
// Test VMs often have no GPU; software rendering avoids a blank first paint there.
app.disableHardwareAcceleration();
app.commandLine.appendSwitch('disable-features', 'CalculateNativeWinOcclusion');
app.commandLine.appendSwitch('disable-backgrounding-occluded-windows');
app.whenReady().then(() => {
  const win = new BrowserWindow({ width: 900, height: 760, title: 'WinMcp Electron Fixture', webPreferences: { contextIsolation: true } });
  win.setMenuBarVisibility(false);
  win.loadFile(path.join(__dirname, 'index.html'));
});
app.on('window-all-closed', () => app.quit());
