"""Settings that have to be in place before NumPy is first imported."""
import os

# NumPy's maths library reserves about 30 MB for every thread it may use and gains nothing past a few of them:
# scoring 18,000 files takes 1.2 ms with four threads or with twenty, and twenty reserved 540 MB more.
os.environ.setdefault("OPENBLAS_NUM_THREADS", str(min(4, os.cpu_count() or 4)))
