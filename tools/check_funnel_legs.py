import sys
sys.path.insert(0, r'D:\descent3-overload-converter\tools')
# Reuse the verifier's CollisionWorld by importing the module (it only runs __main__ under guard)
import importlib.util
spec = importlib.util.spec_from_file_location("voa", r'C:\Users\admin\olmod\tools\verify_outdoor_autopilot.py')
voa = importlib.util.module_from_spec(spec)
spec.loader.exec_module(voa)
world = voa.CollisionWorld(r'C:\ProgramData\Revival\Overload\d3_sp_level01.sp')
# Room46 funnel legs
for name, a, b in [
    ('room46 approach->mouth', (580.90,33.16,452.47), (580.51,30.44,444.25)),
    ('room46 mouth->commit', (580.51,30.44,444.25), (580.51,30.44,433.70)),
    ('room13 approach->mouth', (546.59,55.84,546.77), (539.50,52.83,569.45)),
    ('room13 mouth->commit', (539.50,52.83,569.45), (536.02,52.91,571.89)),
]:
    ok, d, m = world.sphere_sweep_clear(a, b, rad=0.60, step=0.3)
    print(f"{name}: clear={ok} min_dist={d:.2f}m hit={m}")
