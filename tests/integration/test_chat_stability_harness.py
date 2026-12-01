"""Network-free regressions for the live harness' accepted-run capability protocol."""
import importlib.util
from pathlib import Path
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location('live_chat', Path(__file__).with_name('chat-stability-live.py'))
live = importlib.util.module_from_spec(spec)
spec.loader.exec_module(live)


class AcceptedRunTests(unittest.TestCase):
    """An HTTP 202 admission is followed through terminal progress before reading a result."""
    def test_flat_and_wrapped_admissions_preserve_the_capability_header(self):
        """Exercise both Control's flat shape and the older wrapped client fixture shape."""
        admission = {'run': {'id': 'run-1'}, 'capabilityKey': 'fixture-key'}
        for result in [admission, {'taskRun': admission}]:
            with self.subTest(result=result):
                calls = []
                responses = iter([(200, {'status': 'running'}), (200, {'status': 'complete'}), (200, {'message': 'final'})])

                def request(url, data=None, headers=None):
                    """Record the protected test request and return its next protocol response."""
                    calls.append((url, headers))
                    return next(responses)

                with patch.object(live, 'call', request), patch.object(live.time, 'sleep'):
                    self.assertEqual({'message': 'final'}, live.final_result('http://fixture', 202, result))
                self.assertEqual(['/progress', '/progress', '/result'], ['/' + url.rsplit('/', 1)[-1] for url, _ in calls])
                self.assertTrue(all(headers == {'X-Small-Yuki-Run-Key': 'fixture-key'} for _, headers in calls))
                self.assertTrue(all('fixture-key' not in url for url, _ in calls))

    def test_failed_progress_cannot_be_reported_as_a_complete_answer(self):
        """A failed run does not authorize a result read or an invented answer."""
        with patch.object(live, 'call', return_value=(200, {'status': 'failed'})) as request:
            result = live.final_result('http://fixture', 202, {'run': {'id': 'run'}, 'capabilityKey': 'key'})
        self.assertEqual(1, request.call_count)
        self.assertEqual('', result['message'])
        self.assertTrue(result['isTruncated'])


if __name__ == '__main__':
    unittest.main()
