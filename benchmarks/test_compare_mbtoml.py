import datetime
from pathlib import Path
import runpy
import unittest

probe = runpy.run_path(str(Path(__file__).with_name("compare_mbtoml.py")))
decode_tagged = probe["decode_tagged"]
compare_values = probe["compare_values"]


class SemanticVerificationTests(unittest.TestCase):
    def test_decodes_all_scalar_types_and_nested_containers(self):
        tagged = {
            "values": [
                {"type": "string", "value": "中文😀\n"},
                {"type": "integer", "value": "-9223372036854775808"},
                {"type": "float", "value": "-0.0"},
                {"type": "bool", "value": "false"},
                {"type": "datetime", "value": "2026-03-15T09:30:45.123456Z"},
                {"type": "datetime-local", "value": "2026-03-15T09:30:45"},
                {"type": "date-local", "value": "2026-03-15"},
                {"type": "time-local", "value": "09:30:45"},
            ],
        }
        expected = {"values": ["中文😀\n", -(2**63), -0.0, False,
                               datetime.datetime(2026, 3, 15, 9, 30, 45, 123456, datetime.timezone.utc),
                               datetime.datetime(2026, 3, 15, 9, 30, 45),
                               datetime.date(2026, 3, 15), datetime.time(9, 30, 45)]}
        compare_values(decode_tagged(tagged), expected)

    def test_rejects_wrong_keys_values_types_lengths_and_negative_zero(self):
        for actual, expected in [({"a": 1}, {"b": 1}), ({"a": "x"}, {"a": "y"}),
                                 (True, 1), (1.0, 1), ([1], [1, 2]), (0.0, -0.0),
                                 (float("inf"), float("-inf")), (0.0, float("nan"))]:
            with self.subTest(actual=actual, expected=expected), self.assertRaises(ValueError):
                compare_values(actual, expected)

    def test_accepts_nan_and_table_order_independence(self):
        compare_values({"a": float("nan"), "b": 1}, {"b": 1, "a": float("nan")})

    def test_rejects_unknown_tags_and_invalid_booleans(self):
        for value in [{"type": "unknown", "value": "x"}, {"type": "bool", "value": "yes"}]:
            with self.subTest(value=value), self.assertRaises(ValueError):
                decode_tagged(value)


if __name__ == "__main__":
    unittest.main()
